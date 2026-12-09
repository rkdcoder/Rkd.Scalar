using Microsoft.Extensions.Logging;

namespace Rkd.Scalar.HttpLogging.SqlServer
{
    /// <summary>
    /// Writes the application log to SQL Server (see <see cref="SqlServerLogSink{TEntry}"/>). Called by the background
    /// writer of <c>WithAppLogging()</c> and by <c>RkdAppLogging.WriteFatal</c>, never by the code that logged.
    /// </summary>
    internal sealed class SqlServerAppLogSink : SqlServerLogSink<AppLogEntry>, IAppLogSink
    {
        public SqlServerAppLogSink(string connectionString, SqlServerAppLogOptions options, ILogger<SqlServerAppLogSink> logger)
            : base(connectionString, options.Table, options.CreateTable, options.CommandTimeoutSeconds, logger)
        {
        }

        protected override string LogName => "Application log";

        protected override string TableClass => nameof(SqlServerAppLogTable);

        protected override IReadOnlyList<SqlServerLogColumn<AppLogEntry>> Columns => SqlServerAppLogTable.Columns;

        protected override string CreateScript(string table) => SqlServerAppLogTable.CreateScript(table);

        public Task WriteAsync(IReadOnlyList<AppLogEntry> entries, CancellationToken cancellationToken) =>
            WriteEntriesAsync(entries, cancellationToken);
    }
}
