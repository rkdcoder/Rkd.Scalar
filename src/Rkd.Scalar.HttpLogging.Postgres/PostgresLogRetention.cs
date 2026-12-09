using System.Diagnostics;
using Microsoft.Extensions.Configuration;
using Npgsql;
using NpgsqlTypes;

namespace Rkd.Scalar.HttpLogging.Postgres
{
    /// <summary>
    /// Deletes the rows of a log table older than <see cref="RkdLogRetentionOptions.Days"/>, in batches. Holds a
    /// session advisory lock for the run, so only one instance purges a table at a time; the connection is not pooled,
    /// so the lock never outlives the run.
    /// </summary>
    internal sealed class PostgresLogRetention : ILogRetentionTask
    {
        private readonly string _connectionString;

        private readonly PostgresTableName _table;

        private readonly string _timeColumn;

        public PostgresLogRetention(string connectionString, string table, string timeColumn, string logName, RkdLogRetentionOptions options)
        {
            _table = PostgresTableName.Parse(table);
            _timeColumn = timeColumn;
            Options = options;
            Name = $"{logName} {_table.Quoted} (PostgreSQL)";

            _connectionString = new NpgsqlConnectionStringBuilder(connectionString)
            {
                Pooling = false,
                CommandTimeout = options.CommandTimeoutSeconds
            }.ConnectionString;
        }

        public string Name { get; }

        public RkdLogRetentionOptions Options { get; }

        /// <summary>The key of the advisory lock: the same table, the same lock, whatever the application.</summary>
        internal string LockKey => $"Rkd.Scalar.LogRetention:{_table.Quoted}";

        public async Task<LogPurgeResult> PurgeAsync(CancellationToken cancellationToken)
        {
            var days = Options.Days ?? throw new InvalidOperationException("Retention is off: 'Days' is not set.");

            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);

            if (!await TryLockAsync(connection, cancellationToken))
                return new LogPurgeResult(0, Skipped: true, TimeLimitReached: false);

            try
            {
                var cutoff = await CutoffAsync(connection, days, cancellationToken);
                var elapsed = Stopwatch.StartNew();
                var deleted = 0L;

                // ctid finds the rows without depending on a key; the condition is repeated so only old rows are
                // deleted, even in a partitioned table, where a ctid is not unique.
                var sql =
                    $"DELETE FROM {_table.Quoted} WHERE ctid = ANY(ARRAY(" +
                    $"SELECT ctid FROM {_table.Quoted} WHERE \"{_timeColumn}\" < @cutoff LIMIT @batch)) " +
                    $"AND \"{_timeColumn}\" < @cutoff";

                while (true)
                {
                    await using var delete = new NpgsqlCommand(sql, connection);
                    delete.Parameters.Add(new NpgsqlParameter("cutoff", NpgsqlDbType.TimestampTz) { Value = cutoff });
                    delete.Parameters.Add(new NpgsqlParameter("batch", NpgsqlDbType.Integer) { Value = Options.BatchSize });

                    var rows = await delete.ExecuteNonQueryAsync(cancellationToken);
                    deleted += rows;

                    if (rows < Options.BatchSize)
                        return new LogPurgeResult(deleted, Skipped: false, TimeLimitReached: false);

                    if (elapsed.Elapsed >= Options.MaxDuration)
                        return new LogPurgeResult(deleted, Skipped: false, TimeLimitReached: true);
                }
            }
            finally
            {
                await UnlockAsync(connection);
            }
        }

        private async Task<bool> TryLockAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
        {
            await using var command = new NpgsqlCommand("SELECT pg_try_advisory_lock(hashtext(@key))", connection);
            command.Parameters.Add(new NpgsqlParameter("key", NpgsqlDbType.Text) { Value = LockKey });

            return await command.ExecuteScalarAsync(cancellationToken) is true;
        }

        private async Task UnlockAsync(NpgsqlConnection connection)
        {
            try
            {
                await using var command = new NpgsqlCommand("SELECT pg_advisory_unlock(hashtext(@key))", connection);
                command.Parameters.Add(new NpgsqlParameter("key", NpgsqlDbType.Text) { Value = LockKey });
                await command.ExecuteScalarAsync(CancellationToken.None);
            }
            catch
            {
                // The connection is not pooled: closing it ends the session and releases the lock anyway.
            }
        }

        /// <summary>The cut by the database clock: the clock of the application server may be wrong.</summary>
        private static async Task<DateTime> CutoffAsync(NpgsqlConnection connection, int days, CancellationToken cancellationToken)
        {
            await using var command = new NpgsqlCommand("SELECT now() - make_interval(days => @days)", connection);
            command.Parameters.Add(new NpgsqlParameter("days", NpgsqlDbType.Integer) { Value = days });

            return (DateTime)(await command.ExecuteScalarAsync(cancellationToken))!;
        }

        /// <summary>
        /// Registers the purge of <paramref name="table"/> when <c>Retention:Days</c> is set, with the connection of
        /// <c>Retention</c> or, without one, <paramref name="connectionString"/>.
        /// </summary>
        internal static void Register(
            RkdScalarBuilder builder,
            RkdLogRetentionOptions? retention,
            string section,
            string connectionString,
            string table,
            string timeColumn,
            string logName)
        {
            if (retention?.Days is null)
                return;

            retention.Validate(section);

            var purgeConnection = !string.IsNullOrWhiteSpace(retention.ConnectionString)
                ? retention.ConnectionString
                : !string.IsNullOrWhiteSpace(retention.ConnectionStringName)
                    ? builder.Configuration.GetConnectionString(retention.ConnectionStringName)
                      ?? throw new InvalidOperationException(
                          $"{section}: there is no '{retention.ConnectionStringName}' entry in ConnectionStrings.")
                    : connectionString;

            builder.WithLogRetention(_ => new PostgresLogRetention(purgeConnection, table, timeColumn, logName, retention));
        }
    }
}
