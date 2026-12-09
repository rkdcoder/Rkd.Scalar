using Microsoft.Extensions.Logging;

namespace Rkd.Scalar
{
    /// <summary>
    /// Options of <c>WithAppLogging()</c>. Bound from the <c>AppLogging</c> configuration section when it exists,
    /// then changed by the code passed to <c>WithAppLogging</c>.
    /// </summary>
    /// <remarks>
    /// Which logs are written: those at <see cref="MinimumLevel"/> or above that the logging filters let through for
    /// the provider <c>RkdDatabase</c> (<c>"Logging": { "RkdDatabase": { "LogLevel": { ... } } }</c>), which can
    /// only restrict further, per category.
    /// </remarks>
    /// <example>
    /// <code>
    /// "AppLogging": {
    ///   "MinimumLevel": "Warning",
    ///   "MaxEntriesPerMinute": 600
    /// }
    /// </code>
    /// </example>
    public sealed class RkdAppLoggingOptions
    {
        /// <summary>Turns the capture on or off (e.g. per environment). Defaults to <see langword="true"/>.</summary>
        public bool Enabled { get; set; } = true;

        /// <summary>
        /// Lowest level written. Defaults to <see cref="LogLevel.Warning"/>: warnings, errors and critical logs, the
        /// ones needed to find out what went wrong, without the noise of every request.
        /// </summary>
        public LogLevel MinimumLevel { get; set; } = LogLevel.Warning;

        /// <summary>Application name written to every entry. Defaults to <c>HttpLogging:ApplicationName</c>, else the host application name.</summary>
        public string? ApplicationName { get; set; }

        /// <summary>
        /// Most entries accepted per minute (critical logs are always accepted). The rest are counted and one warning
        /// says how many were left out, so an error in a loop does not flood the database. 0 turns the limit off.
        /// Defaults to 600.
        /// </summary>
        public int MaxEntriesPerMinute { get; set; } = 600;

        /// <summary>Longest message kept, in characters. Defaults to 8,000.</summary>
        public int MaxMessageLength { get; set; } = 8_000;

        /// <summary>Longest exception text kept (type, message, stack trace, inner exceptions), in characters. Defaults to 32,000.</summary>
        public int MaxExceptionLength { get; set; } = 32_000;

        /// <summary>
        /// Maximum number of entries waiting to be written. When the queue is full (sinks slower than the logs, or
        /// down), new entries are dropped — the application is never blocked. Defaults to 10,000.
        /// </summary>
        public int QueueCapacity { get; set; } = 10_000;

        /// <summary>Maximum number of entries passed to a sink at once. Defaults to 100.</summary>
        public int BatchSize { get; set; } = 100;

        /// <summary>
        /// How long the queued entries may take to be written when the application stops, and how long
        /// <c>RkdAppLogging.WriteFatal</c> waits. Defaults to 5 seconds.
        /// </summary>
        public TimeSpan ShutdownTimeout { get; set; } = TimeSpan.FromSeconds(5);

        /// <summary>
        /// How long a sink that failed is left alone before it gets entries again; doubles on each consecutive failure,
        /// up to <see cref="MaxFailurePause"/>. While every sink is paused, the entries wait in the queue.
        /// <see cref="TimeSpan.Zero"/> turns the pause off. Defaults to 30 seconds.
        /// </summary>
        public TimeSpan FailurePause { get; set; } = TimeSpan.FromSeconds(30);

        /// <summary>Longest pause of a sink that keeps failing. Defaults to 5 minutes.</summary>
        public TimeSpan MaxFailurePause { get; set; } = TimeSpan.FromMinutes(5);

        /// <summary>Wait before the one new attempt after a transient failure of a sink. Defaults to 1 second.</summary>
        public TimeSpan TransientRetryDelay { get; set; } = TimeSpan.FromSeconds(1);

        /// <summary>
        /// Claims searched, in order, for the user name of the request that was running. Defaults to the ones of
        /// <c>HttpLogging</c>: <c>ClaimTypes.Name</c>, <c>name</c>, <c>preferred_username</c>, <c>unique_name</c>,
        /// <c>ClaimTypes.Email</c>, <c>email</c>.
        /// </summary>
        public string[] UserNameClaimTypes { get; set; } =
        [
            System.Security.Claims.ClaimTypes.Name, "name", "preferred_username", "unique_name",
            System.Security.Claims.ClaimTypes.Email, "email"
        ];

        /// <summary>Decides whether an entry is written (e.g. <c>entry =&gt; entry.Category != "Noisy.Library"</c>).</summary>
        public Func<AppLogEntry, bool>? Filter { get; set; }

        /// <summary>Adds or changes data of the entry before it is queued (e.g. <c>entry.Properties["tenant"] = ...</c>).</summary>
        public Action<AppLogEntry>? Enrich { get; set; }

        internal void Validate()
        {
            if (QueueCapacity <= 0)
                throw new InvalidOperationException("AppLogging: 'QueueCapacity' must be greater than zero.");

            if (BatchSize <= 0)
                throw new InvalidOperationException("AppLogging: 'BatchSize' must be greater than zero.");

            if (MaxEntriesPerMinute < 0)
                throw new InvalidOperationException("AppLogging: 'MaxEntriesPerMinute' cannot be negative.");

            if (MaxMessageLength < 100 || MaxExceptionLength < 100)
                throw new InvalidOperationException("AppLogging: 'MaxMessageLength' and 'MaxExceptionLength' must be at least 100.");

            if (ShutdownTimeout < TimeSpan.Zero || FailurePause < TimeSpan.Zero || MaxFailurePause < TimeSpan.Zero || TransientRetryDelay < TimeSpan.Zero)
                throw new InvalidOperationException(
                    "AppLogging: 'ShutdownTimeout', 'FailurePause', 'MaxFailurePause' and 'TransientRetryDelay' cannot be negative.");
        }
    }
}
