using Rkd.Scalar.HttpLogging.Postgres;

namespace Rkd.Scalar
{
    /// <summary>
    /// Table used by the PostgreSQL HTTP log sink: its columns and the script that creates it.
    /// </summary>
    public static class PostgresHttpLogTable
    {
        internal static readonly PostgresLogColumn<HttpLogEntry>[] Columns =
        [
            new("trace_id", PostgresColumnKind.Text, false, e => e.TraceId),
            new("started_at", PostgresColumnKind.Timestamp, false, e => e.StartedAt.UtcDateTime),
            new("duration_ms", PostgresColumnKind.Double, false, e => e.Duration.TotalMilliseconds),
            new("application_name", PostgresColumnKind.Text, true, e => e.ApplicationName),
            new("method", PostgresColumnKind.Text, false, e => e.Method),
            new("scheme", PostgresColumnKind.Text, true, e => e.Scheme),
            new("host", PostgresColumnKind.Text, true, e => e.Host),
            new("path_base", PostgresColumnKind.Text, true, e => e.PathBase),
            new("path", PostgresColumnKind.Text, false, e => e.Path),
            new("query_string", PostgresColumnKind.Text, true, e => e.QueryString),
            new("route_pattern", PostgresColumnKind.Text, true, e => e.RoutePattern),
            new("protocol", PostgresColumnKind.Text, true, e => e.Protocol),
            new("status_code", PostgresColumnKind.Int, false, e => e.StatusCode),
            new("is_success", PostgresColumnKind.Bool, false, e => e.IsSuccess),
            new("error_code", PostgresColumnKind.Text, true, e => e.ErrorCode),
            new("exception", PostgresColumnKind.Text, true, e => e.Exception),
            new("user_name", PostgresColumnKind.Text, true, e => e.UserName),
            new("user_id", PostgresColumnKind.Text, true, e => e.UserId),
            new("client_ip", PostgresColumnKind.Text, true, e => e.ClientIp),
            new("client_port", PostgresColumnKind.Int, true, e => e.ClientPort),
            new("local_ip", PostgresColumnKind.Text, true, e => e.LocalIp),
            new("local_port", PostgresColumnKind.Int, true, e => e.LocalPort),
            new("connection_id", PostgresColumnKind.Text, true, e => e.ConnectionId),
            new("user_agent", PostgresColumnKind.Text, true, e => e.UserAgent),
            new("referer", PostgresColumnKind.Text, true, e => e.Referer),
            new("locale", PostgresColumnKind.Text, true, e => e.Locale),
            new("request_headers", PostgresColumnKind.Json, true, e => e.RequestHeaders.Count == 0 ? null : PostgresLogTable.Serialize(e.RequestHeaders)),
            new("request_content_type", PostgresColumnKind.Text, true, e => e.RequestContentType),
            new("request_content_length", PostgresColumnKind.BigInt, true, e => e.RequestContentLength),
            new("request_body", PostgresColumnKind.Text, true, e => e.RequestBody),
            new("request_body_truncated", PostgresColumnKind.Bool, false, e => e.RequestBodyTruncated),
            new("response_content_type", PostgresColumnKind.Text, true, e => e.ResponseContentType),
            new("response_size", PostgresColumnKind.BigInt, true, e => e.ResponseSize),
            new("response_body", PostgresColumnKind.Text, true, e => e.ResponseBody),
            new("response_body_truncated", PostgresColumnKind.Bool, false, e => e.ResponseBodyTruncated),
            new("properties", PostgresColumnKind.Json, true, e => e.Properties.Count == 0 ? null : PostgresLogTable.Serialize(e.Properties))
        ];

        /// <summary>
        /// Returns the script that creates the table (and its schema), with indexes on <c>started_at</c> and
        /// <c>trace_id</c> — the <c>traceId</c> of an error response finds its log row.
        /// </summary>
        /// <param name="table">Table name, optionally with schema. Defaults to <c>public.http_logs</c>.</param>
        /// <returns>SQL script, idempotent.</returns>
        public static string CreateScript(string table = "public.http_logs") =>
            PostgresLogTable.CreateScript(table, Columns, "started_at", "trace_id");
    }

    /// <summary>A validated <c>schema.table</c> name. Unquoted names are lower-cased, as PostgreSQL does.</summary>
    internal sealed record PostgresTableName(string Schema, string Table)
    {
        private const int MaxLength = 63;

        public string Quoted => $"\"{Schema}\".\"{Table}\"";

        public string QuotedSchema => $"\"{Schema}\"";

        /// <summary>Index and constraint names are limited to 63 characters.</summary>
        public string IndexSuffix
        {
            get
            {
                var suffix = Schema == "public" ? Table : $"{Schema}_{Table}";
                return suffix.Length > 49 ? suffix[..49] : suffix;
            }
        }

        public static PostgresTableName Parse(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                throw new ArgumentException("The log table name cannot be empty.", nameof(value));

            var parts = value.Trim().Split('.');

            if (parts.Length > 2)
                throw new ArgumentException($"'{value}' is not a valid table name. Use 'table' or 'schema.table'.", nameof(value));

            var names = parts.Select(part => Unquote(part, value)).ToArray();

            return names.Length == 1 ? new PostgresTableName("public", names[0]) : new PostgresTableName(names[0], names[1]);
        }

        private static string Unquote(string part, string value)
        {
            var name = part.Trim();
            var quoted = name.Length >= 2 && name.StartsWith('"') && name.EndsWith('"');

            if (quoted)
                name = name[1..^1];

            if (name.Length == 0 || name.Length > MaxLength || char.IsDigit(name[0]) || name.Any(c => !(char.IsLetterOrDigit(c) || c is '_' or '$')))
                throw new ArgumentException(
                    $"'{value}' is not a valid table name: use letters, digits and '_' (e.g. 'logs.http_requests').",
                    nameof(value));

            return quoted ? name : name.ToLowerInvariant();
        }
    }
}
