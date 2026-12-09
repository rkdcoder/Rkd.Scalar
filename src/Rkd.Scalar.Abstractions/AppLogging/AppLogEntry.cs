using Microsoft.Extensions.Logging;

namespace Rkd.Scalar
{
    /// <summary>
    /// One application log written through <c>ILogger</c> and captured by <c>WithAppLogging()</c>, delivered to every
    /// <see cref="IAppLogSink"/>. Credentials found in the message, the exception and the properties are already
    /// redacted.
    /// </summary>
    public sealed class AppLogEntry
    {
        /// <summary>When the log was written (UTC).</summary>
        public DateTimeOffset LoggedAt { get; set; }

        /// <summary>Application name: <c>AppLogging:ApplicationName</c>, else <c>HttpLogging:ApplicationName</c>, else the host application name.</summary>
        public string? ApplicationName { get; set; }

        /// <summary>Host environment (<c>Production</c>, <c>Development</c>…).</summary>
        public string? Environment { get; set; }

        /// <summary>Machine that ran the application.</summary>
        public string? MachineName { get; set; }

        /// <summary>Process that wrote the log: tells one run of the application from the next (a restart, a recycle).</summary>
        public int ProcessId { get; set; }

        /// <summary>Level of the log.</summary>
        public LogLevel Level { get; set; }

        /// <summary>Logger category (usually the full name of the class that logged).</summary>
        public string Category { get; set; } = string.Empty;

        /// <summary>Event id (0 when none).</summary>
        public int EventId { get; set; }

        /// <summary>Event name, when the event has one.</summary>
        public string? EventName { get; set; }

        /// <summary>Formatted message.</summary>
        public string Message { get; set; } = string.Empty;

        /// <summary>Message template (<c>Order {OrderId} not found</c>), the same for every occurrence: groups them.</summary>
        public string? MessageTemplate { get; set; }

        /// <summary>The whole exception (<c>Exception.ToString()</c>: type, message, stack trace, inner exceptions).</summary>
        public string? Exception { get; set; }

        /// <summary>Full type name of the exception.</summary>
        public string? ExceptionType { get; set; }

        /// <summary>
        /// Short hash that is the same for every occurrence of the same problem (category, exception type and the
        /// methods of its stack trace, or category, event and message template when there is no exception): counts
        /// how often a problem happens and when it started.
        /// </summary>
        public string? Fingerprint { get; set; }

        /// <summary>
        /// Trace identifier of the request (or operation) that was running — the same <c>traceId</c> of the problem
        /// details responses and of the HTTP log.
        /// </summary>
        public string? TraceId { get; set; }

        /// <summary>HTTP method of the request that was running, when there was one.</summary>
        public string? RequestMethod { get; set; }

        /// <summary>Path of the request that was running, when there was one.</summary>
        public string? RequestPath { get; set; }

        /// <summary>User of the request that was running, when authenticated.</summary>
        public string? UserName { get; set; }

        /// <summary>Values of the message template and of the logging scopes (<c>OrderId</c>, <c>RequestId</c>…).</summary>
        public IDictionary<string, object?> Properties { get; set; } = new Dictionary<string, object?>(StringComparer.Ordinal);
    }
}
