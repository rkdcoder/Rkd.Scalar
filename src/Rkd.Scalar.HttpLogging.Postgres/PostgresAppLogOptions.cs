namespace Rkd.Scalar
{
    /// <summary>
    /// Options of <c>WriteAppLogsToPostgres</c>. Bound from the <c>AppLogging:Postgres</c> configuration section
    /// when it exists.
    /// </summary>
    /// <example>
    /// <code>
    /// "AppLogging": {
    ///   "Postgres": { "ConnectionStringName": "Logs", "Table": "logs.app_logs", "CreateTable": true }
    /// }
    /// </code>
    /// </example>
    public sealed class PostgresAppLogOptions
    {
        /// <summary>Connection string. Use <see cref="ConnectionStringName"/> to read it from <c>ConnectionStrings</c>.</summary>
        public string? ConnectionString { get; set; }

        /// <summary>Name of an entry of the <c>ConnectionStrings</c> section (used when <see cref="ConnectionString"/> is empty).</summary>
        public string? ConnectionStringName { get; set; }

        /// <summary>
        /// Table, optionally with its schema (<c>logs.app_logs</c>, <c>"Logs"."AppLogs"</c>). Unquoted names are
        /// lower-cased, as PostgreSQL does; quote a name to keep its case. Defaults to <c>public.app_logs</c>.
        /// </summary>
        public string Table { get; set; } = "public.app_logs";

        /// <summary>
        /// Creates the table (and its schema) on the first write when it does not exist. Requires DDL permissions;
        /// in restricted environments, create it once with <c>PostgresAppLogTable.CreateScript(...)</c>.
        /// Defaults to <see langword="false"/>.
        /// </summary>
        public bool CreateTable { get; set; }

        /// <summary>Timeout of each batch insert, in seconds. Defaults to 30.</summary>
        public int CommandTimeoutSeconds { get; set; } = 30;

        /// <summary>
        /// Automatic purge of the table (section <c>AppLogging:Postgres:Retention</c>): off unless <c>Days</c> is set, e.g.
        /// <c>"Retention": { "Days": 7 }</c>. See <see cref="RkdLogRetentionOptions"/>.
        /// </summary>
        public RkdLogRetentionOptions Retention { get; set; } = new();
    }
}
