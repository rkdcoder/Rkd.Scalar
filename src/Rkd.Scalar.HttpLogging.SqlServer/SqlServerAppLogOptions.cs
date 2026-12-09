namespace Rkd.Scalar
{
    /// <summary>
    /// Options of <c>WriteAppLogsToSqlServer</c>. Bound from the <c>AppLogging:SqlServer</c> configuration section
    /// when it exists.
    /// </summary>
    /// <example>
    /// <code>
    /// "AppLogging": {
    ///   "SqlServer": { "ConnectionStringName": "Logs", "Table": "logs.AppLogs", "CreateTable": true }
    /// }
    /// </code>
    /// </example>
    public sealed class SqlServerAppLogOptions
    {
        /// <summary>Connection string. Use <see cref="ConnectionStringName"/> to read it from <c>ConnectionStrings</c>.</summary>
        public string? ConnectionString { get; set; }

        /// <summary>Name of an entry of the <c>ConnectionStrings</c> section (used when <see cref="ConnectionString"/> is empty).</summary>
        public string? ConnectionStringName { get; set; }

        /// <summary>Table, optionally with its schema (<c>logs.AppLogs</c>, <c>[logs].[AppLogs]</c>). Defaults to <c>dbo.AppLogs</c>.</summary>
        public string Table { get; set; } = "dbo.AppLogs";

        /// <summary>
        /// Creates the table (and its schema) on the first write when it does not exist. Requires DDL permissions;
        /// in restricted environments, create it once with <c>SqlServerAppLogTable.CreateScript(...)</c>.
        /// Defaults to <see langword="false"/>.
        /// </summary>
        public bool CreateTable { get; set; }

        /// <summary>Timeout of each batch insert, in seconds. Defaults to 30.</summary>
        public int CommandTimeoutSeconds { get; set; } = 30;

        /// <summary>
        /// Automatic purge of the table (section <c>AppLogging:SqlServer:Retention</c>): off unless <c>Days</c> is set, e.g.
        /// <c>"Retention": { "Days": 7 }</c>. See <see cref="RkdLogRetentionOptions"/>.
        /// </summary>
        public RkdLogRetentionOptions Retention { get; set; } = new();
    }
}
