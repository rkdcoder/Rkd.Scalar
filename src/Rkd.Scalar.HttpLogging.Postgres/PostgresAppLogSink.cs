using Microsoft.Extensions.Logging;

namespace Rkd.Scalar.HttpLogging.Postgres
{
    /// <summary>
    /// Writes the application log to PostgreSQL (see <see cref="PostgresLogSink{TEntry}"/>). Called by the background
    /// writer of <c>WithAppLogging()</c> and by <c>RkdAppLogging.WriteFatal</c>, never by the code that logged.
    /// </summary>
    internal sealed class PostgresAppLogSink : PostgresLogSink<AppLogEntry>, IAppLogSink
    {
        public PostgresAppLogSink(string connectionString, PostgresAppLogOptions options, ILogger<PostgresAppLogSink> logger)
            : base(connectionString, options.Table, options.CreateTable, options.CommandTimeoutSeconds, logger)
        {
        }

        protected override string LogName => "Application log";

        protected override string TableClass => nameof(PostgresAppLogTable);

        protected override IReadOnlyList<PostgresLogColumn<AppLogEntry>> Columns => PostgresAppLogTable.Columns;

        protected override string CreateScript(string table) => PostgresAppLogTable.CreateScript(table);

        public Task WriteAsync(IReadOnlyList<AppLogEntry> entries, CancellationToken cancellationToken) =>
            WriteEntriesAsync(entries, cancellationToken);
    }
}
