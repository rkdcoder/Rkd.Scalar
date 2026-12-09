using System.Diagnostics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Rkd.Scalar.Logging
{
    /// <summary>
    /// Runs every <see cref="ILogRetentionTask"/> on its own schedule: first after a random delay, then every
    /// <see cref="RkdLogRetentionOptions.Interval"/> (after 1 minute while a backlog remains). A failure is logged and
    /// the task runs again at the next interval; it never stops the application.
    /// </summary>
    internal sealed partial class LogRetentionService : BackgroundService
    {
        private static readonly TimeSpan BacklogDelay = TimeSpan.FromMinutes(1);

        private readonly ILogRetentionTask[] _tasks;

        private readonly ILogger<LogRetentionService> _logger;

        public LogRetentionService(IEnumerable<ILogRetentionTask> tasks, ILogger<LogRetentionService> logger)
        {
            _tasks = tasks.ToArray();
            _logger = logger;
        }

        protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
            Task.WhenAll(_tasks.Select(task => RunAsync(task, stoppingToken)));

        private async Task RunAsync(ILogRetentionTask task, CancellationToken stoppingToken)
        {
            var options = task.Options;
            var delay = options.FirstRunDelay ?? FirstDelay(options.Interval);

            try
            {
                while (true)
                {
                    await Task.Delay(delay, stoppingToken);

                    delay = options.Interval;

                    var elapsed = Stopwatch.StartNew();

                    try
                    {
                        var result = await task.PurgeAsync(stoppingToken);

                        if (result.Skipped)
                            LogSkipped(_logger, task.Name);
                        else if (result.Deleted > 0)
                            LogPurged(_logger, result.Deleted, options.Days ?? 0, task.Name, elapsed.Elapsed);
                        else
                            LogNothingToPurge(_logger, task.Name);

                        if (result.TimeLimitReached && BacklogDelay < delay)
                            delay = BacklogDelay;
                    }
                    catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
                    {
                        LogFailed(_logger, exception, task.Name, delay);
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
            }
        }

        /// <summary>Between 1 and 10 minutes, never longer than the interval: restarts are not slowed down and instances do not purge together.</summary>
        internal static TimeSpan FirstDelay(TimeSpan interval)
        {
            var max = TimeSpan.FromMinutes(10) < interval ? TimeSpan.FromMinutes(10) : interval;
            var min = TimeSpan.FromMinutes(1) < max ? TimeSpan.FromMinutes(1) : max;

            return min + TimeSpan.FromMilliseconds(Random.Shared.NextDouble() * (max - min).TotalMilliseconds);
        }

        [LoggerMessage(EventId = 70, Level = LogLevel.Information, Message = "Log retention deleted {Deleted} rows older than {Days} days from {Table} in {Elapsed}.")]
        private static partial void LogPurged(ILogger logger, long deleted, int days, string table, TimeSpan elapsed);

        [LoggerMessage(EventId = 71, Level = LogLevel.Debug, Message = "Log retention found nothing to delete in {Table}.")]
        private static partial void LogNothingToPurge(ILogger logger, string table);

        [LoggerMessage(EventId = 72, Level = LogLevel.Debug, Message = "Log retention skipped {Table}: another instance of the application is purging it.")]
        private static partial void LogSkipped(ILogger logger, string table);

        [LoggerMessage(EventId = 73, Level = LogLevel.Warning, Message = "Log retention of {Table} failed; it runs again in {Delay}.")]
        private static partial void LogFailed(ILogger logger, Exception exception, string table, TimeSpan delay);
    }
}
