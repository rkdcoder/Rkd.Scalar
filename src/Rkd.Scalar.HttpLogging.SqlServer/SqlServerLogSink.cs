using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;

namespace Rkd.Scalar.HttpLogging.SqlServer
{
    /// <summary>
    /// Writes each batch with one <see cref="SqlBulkCopy"/> (a single round trip, no per-row INSERT). Only the
    /// columns that exist in the table are written, so a table with fewer columns (or extra ones with defaults)
    /// works. Called by a background writer, never by a request; thread-safe.
    /// </summary>
    internal abstract partial class SqlServerLogSink<TEntry>
    {
        private readonly string _connectionString;

        private readonly SqlTableName _table;

        private readonly string _tableSetting;

        private readonly bool _createTable;

        private readonly int _commandTimeoutSeconds;

        private readonly ILogger _logger;

        private volatile SqlServerLogColumn<TEntry>[]? _columns;

        protected SqlServerLogSink(string connectionString, string table, bool createTable, int commandTimeoutSeconds, ILogger logger)
        {
            _connectionString = connectionString;
            _table = SqlTableName.Parse(table);
            _tableSetting = table;
            _createTable = createTable;
            _commandTimeoutSeconds = commandTimeoutSeconds;
            _logger = logger;
        }

        /// <summary>"HTTP log" or "Application log", for the messages.</summary>
        protected abstract string LogName { get; }

        /// <summary>The public class with the creation script (<c>SqlServerHttpLogTable</c>), for the messages.</summary>
        protected abstract string TableClass { get; }

        protected abstract IReadOnlyList<SqlServerLogColumn<TEntry>> Columns { get; }

        protected abstract string CreateScript(string table);

        protected async Task WriteEntriesAsync(IReadOnlyList<TEntry> entries, CancellationToken cancellationToken)
        {
            await using var connection = new SqlConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);

            var columns = _columns ??= await LoadColumnsAsync(connection, cancellationToken);

            using var data = ToDataTable(entries, columns);
            using var bulk = new SqlBulkCopy(connection)
            {
                DestinationTableName = _table.Quoted,
                BatchSize = entries.Count,
                BulkCopyTimeout = _commandTimeoutSeconds
            };

            foreach (var column in columns)
                bulk.ColumnMappings.Add(column.Name, column.Name);

            try
            {
                await bulk.WriteToServerAsync(data, cancellationToken);
            }
            catch (SqlException)
            {
                // The table may have changed (recreated, columns removed): read it again on the next batch.
                _columns = null;
                throw;
            }
        }

        internal static DataTable ToDataTable(IReadOnlyList<TEntry> entries, IReadOnlyList<SqlServerLogColumn<TEntry>> columns)
        {
            var table = new DataTable();

            foreach (var column in columns)
                table.Columns.Add(column.Name, ClrType(column.Type));

            foreach (var entry in entries)
            {
                var row = table.NewRow();

                foreach (var column in columns)
                    row[column.Name] = Normalize(column, column.Value(entry)) ?? DBNull.Value;

                table.Rows.Add(row);
            }

            return table;
        }

        /// <summary>Cuts texts to the column size: one oversized value must not reject the whole batch.</summary>
        private static object? Normalize(SqlServerLogColumn<TEntry> column, object? value) =>
            value is string text && column.Size > 0 && text.Length > column.Size ? text[..column.Size] : value;

        private static Type ClrType(SqlDbType type) => type switch
        {
            SqlDbType.NVarChar or SqlDbType.VarChar => typeof(string),
            SqlDbType.DateTimeOffset => typeof(DateTimeOffset),
            SqlDbType.Float => typeof(double),
            SqlDbType.Int => typeof(int),
            SqlDbType.BigInt => typeof(long),
            SqlDbType.Bit => typeof(bool),
            _ => typeof(object)
        };

        private async Task<SqlServerLogColumn<TEntry>[]> LoadColumnsAsync(SqlConnection connection, CancellationToken cancellationToken)
        {
            var existing = await ReadColumnsAsync(connection, cancellationToken);

            if (existing.Count == 0)
            {
                if (!_createTable)
                    throw new InvalidOperationException(
                        $"The {LogName} table {_table.Quoted} does not exist. Create it with {TableClass}.CreateScript(\"{_tableSetting}\") " +
                        "or set CreateTable = true.");

                try
                {
                    await using var create = new SqlCommand(CreateScript(_tableSetting), connection)
                    {
                        CommandTimeout = _commandTimeoutSeconds
                    };
                    await create.ExecuteNonQueryAsync(cancellationToken);

                    SqlServerLogMessages.TableCreated(_logger, LogName, _table.Quoted);
                }
                catch (SqlException)
                {
                    // Another instance (or the other log, in the same schema) created it at the same time: use it.
                    if ((await ReadColumnsAsync(connection, cancellationToken)).Count == 0)
                        throw;
                }

                existing = await ReadColumnsAsync(connection, cancellationToken);
            }

            var columns = Columns.Where(c => existing.Contains(c.Name)).ToArray();

            if (columns.Length < Columns.Count)
            {
                var missing = Columns.Where(c => !existing.Contains(c.Name)).Select(c => c.Name);
                SqlServerLogMessages.ColumnsIgnored(_logger, LogName, _table.Quoted, string.Join(", ", missing));
            }

            return columns;
        }

        private async Task<HashSet<string>> ReadColumnsAsync(SqlConnection connection, CancellationToken cancellationToken)
        {
            await using var command = new SqlCommand("SELECT name FROM sys.columns WHERE object_id = OBJECT_ID(@table, N'U')", connection);
            command.Parameters.Add(new SqlParameter("@table", SqlDbType.NVarChar, 300) { Value = _table.Quoted });

            var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            await using var reader = await command.ExecuteReaderAsync(cancellationToken);

            while (await reader.ReadAsync(cancellationToken))
                columns.Add(reader.GetString(0));

            return columns;
        }
    }

    internal static partial class SqlServerLogMessages
    {
        [LoggerMessage(EventId = 40, Level = LogLevel.Information, Message = "{Log} table {Table} created.")]
        public static partial void TableCreated(ILogger logger, string log, string table);

        [LoggerMessage(EventId = 41, Level = LogLevel.Information, Message = "{Log} table {Table} has no column(s) {Columns}; these values are not written.")]
        public static partial void ColumnsIgnored(ILogger logger, string log, string table, string columns);
    }
}
