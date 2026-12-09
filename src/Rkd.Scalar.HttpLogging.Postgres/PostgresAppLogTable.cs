using Rkd.Scalar.HttpLogging.Postgres;

namespace Rkd.Scalar
{
    /// <summary>
    /// Table used by the PostgreSQL application log sink: its columns and the script that creates it.
    /// </summary>
    public static class PostgresAppLogTable
    {
        internal static readonly PostgresLogColumn<AppLogEntry>[] Columns =
        [
            new("logged_at", PostgresColumnKind.Timestamp, false, e => e.LoggedAt.UtcDateTime),
            new("application_name", PostgresColumnKind.Text, true, e => e.ApplicationName),
            new("environment", PostgresColumnKind.Text, true, e => e.Environment),
            new("machine_name", PostgresColumnKind.Text, true, e => e.MachineName),
            new("process_id", PostgresColumnKind.Int, true, e => e.ProcessId),
            new("level", PostgresColumnKind.Text, false, e => e.Level.ToString()),
            new("category", PostgresColumnKind.Text, false, e => e.Category),
            new("event_id", PostgresColumnKind.Int, true, e => e.EventId),
            new("event_name", PostgresColumnKind.Text, true, e => e.EventName),
            new("message", PostgresColumnKind.Text, false, e => e.Message),
            new("message_template", PostgresColumnKind.Text, true, e => e.MessageTemplate),
            new("exception", PostgresColumnKind.Text, true, e => e.Exception),
            new("exception_type", PostgresColumnKind.Text, true, e => e.ExceptionType),
            new("fingerprint", PostgresColumnKind.Text, true, e => e.Fingerprint),
            new("trace_id", PostgresColumnKind.Text, true, e => e.TraceId),
            new("request_method", PostgresColumnKind.Text, true, e => e.RequestMethod),
            new("request_path", PostgresColumnKind.Text, true, e => e.RequestPath),
            new("user_name", PostgresColumnKind.Text, true, e => e.UserName),
            new("properties", PostgresColumnKind.Json, true, e => e.Properties.Count == 0 ? null : PostgresLogTable.Serialize(e.Properties))
        ];

        /// <summary>
        /// Returns the script that creates the table (and its schema), with indexes on <c>logged_at</c>,
        /// <c>trace_id</c> (the <c>traceId</c> of an error response finds its logs, next to its HTTP log row) and
        /// <c>fingerprint</c> (every occurrence of the same problem).
        /// </summary>
        /// <param name="table">Table name, optionally with schema. Defaults to <c>public.app_logs</c>.</param>
        /// <returns>SQL script, idempotent.</returns>
        public static string CreateScript(string table = "public.app_logs") =>
            PostgresLogTable.CreateScript(table, Columns, "logged_at", "trace_id", "fingerprint");
    }
}
