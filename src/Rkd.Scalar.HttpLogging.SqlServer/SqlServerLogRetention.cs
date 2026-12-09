using System.Data;
using System.Diagnostics;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;

namespace Rkd.Scalar.HttpLogging.SqlServer
{
    /// <summary>
    /// Deletes the rows of a log table older than <see cref="RkdLogRetentionOptions.Days"/>, in batches. Holds a
    /// session application lock (<c>sp_getapplock</c>) for the run, so only one instance purges a table at a time;
    /// the connection is not pooled, so the lock never outlives the run.
    /// </summary>
    internal sealed class SqlServerLogRetention : ILogRetentionTask
    {
        private readonly string _connectionString;

        private readonly SqlTableName _table;

        private readonly string _timeColumn;

        public SqlServerLogRetention(string connectionString, string table, string timeColumn, string logName, RkdLogRetentionOptions options)
        {
            _table = SqlTableName.Parse(table);
            _timeColumn = timeColumn;
            Options = options;
            Name = $"{logName} {_table.Quoted} (SQL Server)";

            _connectionString = new SqlConnectionStringBuilder(connectionString) { Pooling = false }.ConnectionString;
        }

        public string Name { get; }

        public RkdLogRetentionOptions Options { get; }

        /// <summary>The resource of the application lock: the same table, the same lock, whatever the application.</summary>
        internal string LockKey => $"Rkd.Scalar.LogRetention:{_table.Quoted}";

        public async Task<LogPurgeResult> PurgeAsync(CancellationToken cancellationToken)
        {
            var days = Options.Days ?? throw new InvalidOperationException("Retention is off: 'Days' is not set.");

            await using var connection = new SqlConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);

            if (!await TryLockAsync(connection, cancellationToken))
                return new LogPurgeResult(0, Skipped: true, TimeLimitReached: false);

            try
            {
                var cutoff = await CutoffAsync(connection, days, cancellationToken);
                var elapsed = Stopwatch.StartNew();
                var deleted = 0L;

                while (true)
                {
                    await using var delete = new SqlCommand(
                        $"DELETE TOP (@batch) FROM {_table.Quoted} WHERE [{_timeColumn}] < @cutoff", connection)
                    {
                        CommandTimeout = Options.CommandTimeoutSeconds
                    };
                    delete.Parameters.Add(new SqlParameter("@batch", SqlDbType.Int) { Value = Options.BatchSize });
                    delete.Parameters.Add(new SqlParameter("@cutoff", SqlDbType.DateTimeOffset) { Value = cutoff });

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

        private async Task<bool> TryLockAsync(SqlConnection connection, CancellationToken cancellationToken)
        {
            await using var command = new SqlCommand(
                "DECLARE @result int; " +
                "EXEC @result = sp_getapplock @Resource = @key, @LockMode = 'Exclusive', @LockOwner = 'Session', @LockTimeout = 0; " +
                "SELECT @result;", connection);
            command.Parameters.Add(new SqlParameter("@key", SqlDbType.NVarChar, 255) { Value = LockKey });

            // 0 or 1: granted; negative: held by another session (or failed).
            return await command.ExecuteScalarAsync(cancellationToken) is int result && result >= 0;
        }

        private async Task UnlockAsync(SqlConnection connection)
        {
            try
            {
                await using var command = new SqlCommand(
                    "EXEC sp_releaseapplock @Resource = @key, @LockOwner = 'Session';", connection);
                command.Parameters.Add(new SqlParameter("@key", SqlDbType.NVarChar, 255) { Value = LockKey });
                await command.ExecuteNonQueryAsync(CancellationToken.None);
            }
            catch
            {
                // The connection is not pooled: closing it ends the session and releases the lock anyway.
            }
        }

        /// <summary>The cut by the database clock: the clock of the application server may be wrong.</summary>
        private static async Task<DateTimeOffset> CutoffAsync(SqlConnection connection, int days, CancellationToken cancellationToken)
        {
            await using var command = new SqlCommand("SELECT DATEADD(day, -@days, SYSDATETIMEOFFSET());", connection);
            command.Parameters.Add(new SqlParameter("@days", SqlDbType.Int) { Value = days });

            return (DateTimeOffset)(await command.ExecuteScalarAsync(cancellationToken))!;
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

            builder.WithLogRetention(_ => new SqlServerLogRetention(purgeConnection, table, timeColumn, logName, retention));
        }
    }
}
