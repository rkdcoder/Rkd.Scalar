using Microsoft.Extensions.Logging;
using Rkd.Scalar.Logging;

namespace Rkd.Scalar.AppLogging
{
    /// <summary>
    /// Reads the application log queue and calls the sinks in batches (see <see cref="LogWriterService{TEntry, TSink}"/>).
    /// Its own logs, and those of the sinks, never reach the sinks. While running, it also captures the exceptions of
    /// tasks nobody observed (as errors) and the unhandled exception that terminates the process (written at once).
    /// </summary>
    internal sealed partial class AppLogWriterService : LogWriterService<AppLogEntry, IAppLogSink>
    {
        private const string UnobservedTaskCategory = "Rkd.Scalar.UnobservedTaskException";

        private readonly AppLogPipeline _pipeline;

        private readonly RkdAppLoggingOptions _options;

        private readonly ILogger<AppLogWriterService> _logger;

        private readonly ILogger _unobservedLogger;

        private bool _subscribed;

        public AppLogWriterService(
            AppLogPipeline pipeline,
            IEnumerable<IAppLogSink> sinks,
            RkdAppLoggingOptions options,
            ILogger<AppLogWriterService> logger,
            ILoggerFactory loggerFactory)
            : base(pipeline.Reader, sinks)
        {
            _pipeline = pipeline;
            _options = options;
            _logger = logger;
            _unobservedLogger = loggerFactory.CreateLogger(UnobservedTaskCategory);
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
                    "WithAppLogging() has no destination. Add a sink: WithAppLogSink<T>(), or a package such as " +
                    "Rkd.Scalar.HttpLogging.Postgres (WriteAppLogsToPostgres).");

            if (_options.Enabled)
            {
                TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
                AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
                _subscribed = true;
            }

            return base.StartAsync(cancellationToken);
        }

        public override async Task StopAsync(CancellationToken cancellationToken)
        {
            Unsubscribe();
            await base.StopAsync(cancellationToken);
        }

        public override void Dispose()
        {
            Unsubscribe();
            base.Dispose();
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            // Only on this flow (an async method gives the caller its context back): the logs written while the
            // sinks run are not captured, or a failing database would feed the queue with its own failures.
            AppLogPipeline.Suppressed = true;

            await base.ExecuteAsync(stoppingToken);
        }

        protected override void OnStopping() => _pipeline.ReportOverLimit(onlyAtTheTurnOfTheMinute: false);

        protected override Task WriteToSinkAsync(IAppLogSink sink, IReadOnlyList<AppLogEntry> entries, CancellationToken cancellationToken) =>
            sink.WriteAsync(entries, cancellationToken);

        protected override long TakeDropped() => _pipeline.TakeDropped();

        private void Unsubscribe()
        {
            if (!_subscribed)
                return;

            _subscribed = false;
            TaskScheduler.UnobservedTaskException -= OnUnobservedTaskException;
            AppDomain.CurrentDomain.UnhandledException -= OnUnhandledException;
        }

        private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e) =>
            LogUnobservedTaskException(_unobservedLogger, e.Exception);

        private void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            if (!e.IsTerminating)
                return;

            var exception = e.ExceptionObject as Exception
                ?? new InvalidOperationException($"Unhandled non-exception object: {e.ExceptionObject}");

            // The process ends right after this handler: the queue would never be written, so write it now.
            _pipeline.WriteNow(_pipeline.Create(
                RkdAppLogging.FatalCategory,
                LogLevel.Critical,
                new EventId(66, "UnhandledException"),
                "Unhandled exception: the process is terminating.",
                exception));
        }

        protected override void LogSinkFailed(Exception exception, string sink, int count, int failures, TimeSpan pause) =>
            LogSinkFailedMessage(_logger, exception, sink, count, failures, pause);

        protected override void LogSinkRecovered(string sink, int failures, long skipped) =>
            LogSinkRecoveredMessage(_logger, sink, failures, skipped);

        protected override void LogDropped(long dropped, int capacity) => LogDroppedMessage(_logger, dropped, capacity);

        protected override void LogShutdownDiscarded(string sink, int count) => LogShutdownDiscardedMessage(_logger, sink, count);

        [LoggerMessage(EventId = 60, Level = LogLevel.Warning, Message = "Application log sink {Sink} failed to write {Count} entries ({Failures} consecutive failures); the entries were discarded and the sink pauses for {Pause}.")]
        private static partial void LogSinkFailedMessage(ILogger logger, Exception exception, string sink, int count, int failures, TimeSpan pause);

        [LoggerMessage(EventId = 61, Level = LogLevel.Information, Message = "Application log sink {Sink} recovered after {Failures} failures ({Skipped} entries were not written to it while it was paused).")]
        private static partial void LogSinkRecoveredMessage(ILogger logger, string sink, int failures, long skipped);

        [LoggerMessage(EventId = 62, Level = LogLevel.Warning, Message = "{Dropped} application log entries were dropped because the queue was full (capacity {Capacity}); the sinks are slower than the logs or their destination is down.")]
        private static partial void LogDroppedMessage(ILogger logger, long dropped, int capacity);

        [LoggerMessage(EventId = 63, Level = LogLevel.Warning, Message = "Application log sink {Sink} did not finish writing {Count} entries before the shutdown timeout.")]
        private static partial void LogShutdownDiscardedMessage(ILogger logger, string sink, int count);

        [LoggerMessage(EventId = 64, Level = LogLevel.Error, Message = "A task failed and its exception was never observed (awaited or read).")]
        private static partial void LogUnobservedTaskException(ILogger logger, Exception exception);
    }
}
