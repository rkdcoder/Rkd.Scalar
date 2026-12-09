using Microsoft.Extensions.Logging;

namespace Rkd.Scalar.HttpLogging.SqlServer
{
    /// <summary>
    /// Writes the HTTP log to SQL Server (see <see cref="SqlServerLogSink{TEntry}"/>). Called by the background writer
    /// of <c>WithHttpLogging()</c>, never by a request.
    /// </summary>
    internal sealed class SqlServerHttpLogSink : SqlServerLogSink<HttpLogEntry>, IHttpLogSink
    {
        public SqlServerHttpLogSink(string connectionString, SqlServerHttpLogOptions options, ILogger<SqlServerHttpLogSink> logger)
            : base(connectionString, options.Table, options.CreateTable, options.CommandTimeoutSeconds, logger)
        {
        }

        protected override string LogName => "HTTP log";

        protected override string TableClass => nameof(SqlServerHttpLogTable);

        protected override IReadOnlyList<SqlServerLogColumn<HttpLogEntry>> Columns => SqlServerHttpLogTable.Columns;

        protected override string CreateScript(string table) => SqlServerHttpLogTable.CreateScript(table);

        public Task WriteAsync(IReadOnlyList<HttpLogEntry> entries, CancellationToken cancellationToken) =>
            WriteEntriesAsync(entries, cancellationToken);
    }
}
