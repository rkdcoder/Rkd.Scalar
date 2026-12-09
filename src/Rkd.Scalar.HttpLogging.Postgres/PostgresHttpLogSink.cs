using Microsoft.Extensions.Logging;

namespace Rkd.Scalar.HttpLogging.Postgres
{
    /// <summary>
    /// Writes the HTTP log to PostgreSQL (see <see cref="PostgresLogSink{TEntry}"/>). Called by the background writer
    /// of <c>WithHttpLogging()</c>, never by a request.
    /// </summary>
    internal sealed class PostgresHttpLogSink : PostgresLogSink<HttpLogEntry>, IHttpLogSink
    {
        public PostgresHttpLogSink(string connectionString, PostgresHttpLogOptions options, ILogger<PostgresHttpLogSink> logger)
            : base(connectionString, options.Table, options.CreateTable, options.CommandTimeoutSeconds, logger)
        {
        }

        protected override string LogName => "HTTP log";

        protected override string TableClass => nameof(PostgresHttpLogTable);

        protected override IReadOnlyList<PostgresLogColumn<HttpLogEntry>> Columns => PostgresHttpLogTable.Columns;

        protected override string CreateScript(string table) => PostgresHttpLogTable.CreateScript(table);

        public Task WriteAsync(IReadOnlyList<HttpLogEntry> entries, CancellationToken cancellationToken) =>
            WriteEntriesAsync(entries, cancellationToken);
    }
}
