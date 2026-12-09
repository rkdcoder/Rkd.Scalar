using System.Data;
using System.Text.Json;
using Rkd.Scalar.HttpLogging.SqlServer;

namespace Rkd.Scalar
{
    /// <summary>
    /// Table used by the SQL Server application log sink: its columns and the script that creates it.
    /// </summary>
    public static class SqlServerAppLogTable
    {
        private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

        internal static readonly SqlServerLogColumn<AppLogEntry>[] Columns =
        [
            new("LoggedAt", SqlDbType.DateTimeOffset, 0, false, e => e.LoggedAt),
            new("ApplicationName", SqlDbType.NVarChar, 256, true, e => e.ApplicationName),
            new("Environment", SqlDbType.NVarChar, 64, true, e => e.Environment),
            new("MachineName", SqlDbType.NVarChar, 128, true, e => e.MachineName),
            new("ProcessId", SqlDbType.Int, 0, true, e => e.ProcessId),
            new("Level", SqlDbType.VarChar, 16, false, e => e.Level.ToString()),
            new("Category", SqlDbType.NVarChar, 512, false, e => e.Category),
            new("EventId", SqlDbType.Int, 0, true, e => e.EventId),
            new("EventName", SqlDbType.NVarChar, 256, true, e => e.EventName),
            new("Message", SqlDbType.NVarChar, -1, false, e => e.Message),
            new("MessageTemplate", SqlDbType.NVarChar, -1, true, e => e.MessageTemplate),
            new("Exception", SqlDbType.NVarChar, -1, true, e => e.Exception),
            new("ExceptionType", SqlDbType.NVarChar, 512, true, e => e.ExceptionType),
            new("Fingerprint", SqlDbType.VarChar, 32, true, e => e.Fingerprint),
            new("TraceId", SqlDbType.NVarChar, 128, true, e => e.TraceId),
            new("RequestMethod", SqlDbType.VarChar, 16, true, e => e.RequestMethod),
            new("RequestPath", SqlDbType.NVarChar, 2048, true, e => e.RequestPath),
            new("UserName", SqlDbType.NVarChar, 256, true, e => e.UserName),
            new("Properties", SqlDbType.NVarChar, -1, true, e => e.Properties.Count == 0 ? null : JsonSerializer.Serialize(e.Properties, Json))
        ];

        /// <summary>
        /// Returns the script that creates the table (and its schema), with indexes on <c>LoggedAt</c>,
        /// <c>TraceId</c> (the <c>traceId</c> of an error response finds its logs, next to its HTTP log row) and
        /// <c>Fingerprint</c> (every occurrence of the same problem).
        /// </summary>
        /// <param name="table">Table name, optionally with schema. Defaults to <c>dbo.AppLogs</c>.</param>
        /// <returns>T-SQL script, idempotent.</returns>
        public static string CreateScript(string table = "dbo.AppLogs") =>
            SqlServerLogTable.CreateScript(table, Columns, "LoggedAt", "TraceId", "Fingerprint");
    }
}
