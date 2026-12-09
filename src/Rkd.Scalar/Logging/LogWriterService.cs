using System.Data.Common;
using System.Threading.Channels;
using Microsoft.Extensions.Hosting;

namespace Rkd.Scalar.Logging
{
    /// <summary>
    /// Reads a log queue and calls the sinks with batches of the entries available at the moment (no waiting to fill
    /// a batch), isolated from each other: a failing sink does not stop the others. Shared by the HTTP log and the
    /// application log.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A sink that fails is paused (<c>FailurePause</c>, doubling on each consecutive failure up to
    /// <c>MaxFailurePause</c>), so a database that is down is not hit, and waited for, on every batch. While every
    /// sink is paused the writer waits and the entries stay in the bounded queue, to be written when the destination
    /// comes back; a paused sink next to a working one misses the batches of its pause.
    /// </para>
    /// <para>
    /// A transient failure (<see cref="DbException.IsTransient"/>, <see cref="TimeoutException"/>) is retried once
    /// before the batch is given up. Queued entries are written when the application stops, within the shutdown
    /// timeout, ignoring the pauses.
    /// </para>
    /// </remarks>
    internal abstract class LogWriterService<TEntry, TSink> : BackgroundService
        where TSink : class
    {
        private static readonly TimeSpan WarningInterval = TimeSpan.FromMinutes(1);

        private readonly ChannelReader<TEntry> _reader;

        private readonly TSink[] _sinks;

        private readonly Dictionary<TSink, SinkState> _states = new(ReferenceEqualityComparer.Instance);

        private DateTimeOffset _lastDropWarning = DateTimeOffset.MinValue;

        protected LogWriterService(ChannelReader<TEntry> reader, IEnumerable<TSink> sinks)
        {
            _reader = reader;
            _sinks = sinks.ToArray();

            foreach (var sink in _sinks)
                _states[sink] = new SinkState();
        }

        protected IReadOnlyList<TSink> Sinks => _sinks;

        protected abstract int BatchSize { get; }

        protected abstract int QueueCapacity { get; }

        protected abstract TimeSpan ShutdownTimeout { get; }

        protected abstract TimeSpan FailurePause { get; }

        protected abstract TimeSpan MaxFailurePause { get; }

        protected abstract TimeSpan TransientRetryDelay { get; }

        protected abstract Task WriteToSinkAsync(TSink sink, IReadOnlyList<TEntry> entries, CancellationToken cancellationToken);

        /// <summary>Entries dropped by the queue since the last call.</summary>
        protected abstract long TakeDropped();

        /// <summary>Called once when the application stops, before the queued entries are written.</summary>
        protected virtual void OnStopping()
        {
        }

        protected abstract void LogSinkFailed(Exception exception, string sink, int count, int failures, TimeSpan pause);

        protected abstract void LogSinkRecovered(string sink, int failures, long skipped);

        protected abstract void LogDropped(long dropped, int capacity);

        protected abstract void LogShutdownDiscarded(string sink, int count);

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            var batch = new List<TEntry>(Math.Max(1, BatchSize));

            try
            {
                while (await _reader.WaitToReadAsync(stoppingToken))
                {
                    // Every sink paused after a failure: wait, so the entries stay queued (bounded) instead of lost.
                    var wait = PausedFor(DateTimeOffset.UtcNow);

                    if (wait > TimeSpan.Zero)
                    {
                        await Task.Delay(wait, stoppingToken);
                        continue;
                    }

                    while (batch.Count < BatchSize && _reader.TryRead(out var entry))
                        batch.Add(entry);

                    await WriteAsync(batch, honorPause: true, stoppingToken);
                    batch.Clear();

                    ReportDropped();
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
            }

            OnStopping();

            // Application stopping: write what is still queued, within the shutdown timeout.
            using var shutdown = new CancellationTokenSource(ShutdownTimeout);

            while (!shutdown.IsCancellationRequested && _reader.TryRead(out var pending))
            {
                batch.Add(pending);

                if (batch.Count == BatchSize)
                {
                    await WriteAsync(batch, honorPause: false, shutdown.Token);
                    batch.Clear();
                }
            }

            if (batch.Count > 0 && !shutdown.IsCancellationRequested)
                await WriteAsync(batch, honorPause: false, shutdown.Token);

            ReportDropped();
        }

        /// <summary>How long until a sink accepts entries again, when all of them are paused; zero otherwise.</summary>
        private TimeSpan PausedFor(DateTimeOffset now)
        {
            if (_sinks.Length == 0)
                return TimeSpan.Zero;

            var earliest = DateTimeOffset.MaxValue;

            foreach (var state in _states.Values)
            {
                if (state.PausedUntil <= now)
                    return TimeSpan.Zero;

                if (state.PausedUntil < earliest)
                    earliest = state.PausedUntil;
            }

            return earliest - now;
        }

        private async Task WriteAsync(List<TEntry> batch, bool honorPause, CancellationToken cancellationToken)
        {
            if (batch.Count == 0)
                return;

            // A copy, so sinks never see the list reused for the next batch.
            var entries = batch.ToArray();

            foreach (var sink in _sinks)
            {
                var state = _states[sink];
                var name = sink.GetType().Name;

                if (honorPause && state.PausedUntil > DateTimeOffset.UtcNow)
                {
                    state.Skipped += entries.Length;
                    continue;
                }

                try
                {
                    await WriteWithRetryAsync(sink, entries, cancellationToken);

                    if (state.Failures > 0)
                    {
                        LogSinkRecovered(name, state.Failures, state.Skipped);
                        state.Failures = 0;
                        state.Skipped = 0;
                        state.PausedUntil = DateTimeOffset.MinValue;
                    }
                }
                catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    state.Failures++;

                    // Never penalizes the application: pause the sink, log (at most once a minute per sink) and move on.
                    var now = DateTimeOffset.UtcNow;
                    var pause = PauseAfter(state.Failures);

                    state.PausedUntil = now + pause;

                    if (now - state.LastWarning >= WarningInterval)
                    {
                        state.LastWarning = now;
                        LogSinkFailed(exception, name, entries.Length, state.Failures, pause);
                    }
                }
                catch (OperationCanceledException)
                {
                    LogShutdownDiscarded(name, entries.Length);
                }
            }
        }

        private async Task WriteWithRetryAsync(TSink sink, TEntry[] entries, CancellationToken cancellationToken)
        {
            try
            {
                await WriteToSinkAsync(sink, entries, cancellationToken);
            }
            catch (Exception exception) when (IsTransient(exception) && !cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(TransientRetryDelay, cancellationToken);
                await WriteToSinkAsync(sink, entries, cancellationToken);
            }
        }

        /// <summary>Pause after <paramref name="failures"/> consecutive failures: doubles each time, up to the maximum.</summary>
        internal TimeSpan PauseAfter(int failures)
        {
            if (FailurePause <= TimeSpan.Zero || failures <= 0)
                return TimeSpan.Zero;

            var max = MaxFailurePause > FailurePause ? MaxFailurePause : FailurePause;
            var factor = Math.Pow(2, Math.Min(failures - 1, 30));
            var ticks = FailurePause.Ticks * factor;

            return ticks >= max.Ticks ? max : TimeSpan.FromTicks((long)ticks);
        }

        internal static bool IsTransient(Exception exception)
        {
            for (var current = exception; current is not null; current = current.InnerException)
            {
                if (current is DbException { IsTransient: true } or TimeoutException)
                    return true;
            }

            return false;
        }

        private void ReportDropped()
        {
            var now = DateTimeOffset.UtcNow;

            if (now - _lastDropWarning < WarningInterval)
                return;

            var dropped = TakeDropped();

            if (dropped > 0)
            {
                _lastDropWarning = now;
                LogDropped(dropped, QueueCapacity);
            }
        }

        private sealed class SinkState
        {
            public int Failures { get; set; }

            public long Skipped { get; set; }

            public DateTimeOffset PausedUntil { get; set; } = DateTimeOffset.MinValue;

            public DateTimeOffset LastWarning { get; set; } = DateTimeOffset.MinValue;
        }
    }
}
