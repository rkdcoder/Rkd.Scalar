using Microsoft.Extensions.Logging;
using Rkd.Scalar.Logging;

namespace Rkd.Scalar.HttpLogging
{
    /// <summary>
    /// Reads the HTTP log queue and calls the sinks in batches, isolated from each other (see
    /// <see cref="LogWriterService{TEntry, TSink}"/>: a failing sink is paused, transient failures are retried once,
    /// queued entries are written when the application stops, within <see cref="RkdHttpLoggingOptions.ShutdownTimeout"/>).
    /// </summary>
    internal sealed partial class HttpLogWriterService : LogWriterService<HttpLogEntry, IHttpLogSink>
    {
        private readonly HttpLogQueue _queue;

        private readonly RkdHttpLoggingOptions _options;

        private readonly ILogger<HttpLogWriterService> _logger;

        public HttpLogWriterService(
            HttpLogQueue queue,
            IEnumerable<IHttpLogSink> sinks,
            RkdHttpLoggingOptions options,
            ILogger<HttpLogWriterService> logger)
            : base(queue.Reader, sinks)
        {
            _queue = queue;
            _options = options;
            _logger = logger;
        }

        protected override int BatchSize => _options.BatchSize;

        protected override int QueueCapacity => _options.QueueCapacity;

        protected override TimeSpan ShutdownTimeout => _options.ShutdownTimeout;

        protected override TimeSpan FailurePause => _options.FailurePause;

        protected override TimeSpan MaxFailurePause => _options.MaxFailurePause;

        protected override TimeSpan TransientRetryDelay => _options.TransientRetryDelay;

        public override Task StartAsync(CancellationToken cancellationToken)
        {
            _options.Validate();

            if (_options.Enabled && Sinks.Count == 0)
                throw new InvalidOperationException(
                    "WithHttpLogging() has no destination. Add a sink: WithHttpLogSink<T>(), or a package such as " +
                    "Rkd.Scalar.HttpLogging.SqlServer (WriteHttpLogsToSqlServer).");

            return base.StartAsync(cancellationToken);
        }

        protected override Task WriteToSinkAsync(IHttpLogSink sink, IReadOnlyList<HttpLogEntry> entries, CancellationToken cancellationToken) =>
            sink.WriteAsync(entries, cancellationToken);

        protected override long TakeDropped() => _queue.TakeDropped();

        protected override void LogSinkFailed(Exception exception, string sink, int count, int failures, TimeSpan pause) =>
            LogSinkFailedMessage(_logger, exception, sink, count, failures, pause);

        protected override void LogSinkRecovered(string sink, int failures, long skipped) =>
            LogSinkRecoveredMessage(_logger, sink, failures, skipped);

        protected override void LogDropped(long dropped, int capacity) => LogDroppedMessage(_logger, dropped, capacity);

        protected override void LogShutdownDiscarded(string sink, int count) => LogShutdownDiscardedMessage(_logger, sink, count);

        [LoggerMessage(EventId = 30, Level = LogLevel.Warning, Message = "HTTP log sink {Sink} failed to write {Count} entries ({Failures} consecutive failures); the entries were discarded and the sink pauses for {Pause}.")]
        private static partial void LogSinkFailedMessage(ILogger logger, Exception exception, string sink, int count, int failures, TimeSpan pause);

        [LoggerMessage(EventId = 31, Level = LogLevel.Information, Message = "HTTP log sink {Sink} recovered after {Failures} failures ({Skipped} entries were not written to it while it was paused).")]
        private static partial void LogSinkRecoveredMessage(ILogger logger, string sink, int failures, long skipped);

        [LoggerMessage(EventId = 32, Level = LogLevel.Warning, Message = "{Dropped} HTTP log entries were dropped because the queue was full (capacity {Capacity}); the sinks are slower than the traffic or their destination is down.")]
        private static partial void LogDroppedMessage(ILogger logger, long dropped, int capacity);

        [LoggerMessage(EventId = 33, Level = LogLevel.Warning, Message = "HTTP log sink {Sink} did not finish writing {Count} entries before the shutdown timeout.")]
        private static partial void LogShutdownDiscardedMessage(ILogger logger, string sink, int count);
    }
}
