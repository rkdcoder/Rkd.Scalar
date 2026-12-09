using System.Diagnostics;
using System.Globalization;
using System.Security.Claims;
using System.Threading.Channels;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Rkd.Scalar.AppLogging
{
    /// <summary>
    /// The application log of one host: turns <c>ILogger</c> calls into <see cref="AppLogEntry"/> (redacted,
    /// fingerprinted, with the request that was running), limits them per minute and queues them for
    /// <see cref="AppLogWriterService"/>. Also writes directly to the sinks when the application is about to stop
    /// because of an unhandled exception (<see cref="RkdAppLogging.WriteFatal"/>).
    /// </summary>
    internal sealed class AppLogPipeline : IDisposable
    {
        private const string OriginalFormat = "{OriginalFormat}";

        private const int MaxProperties = 50;

        private const int MaxPropertyLength = 2_000;

        /// <summary>Set on the flow of the writer (and of the direct writes): the logs of the sinks never reach the sinks.</summary>
        private static readonly AsyncLocal<bool> SuppressedFlow = new();

        private static readonly object ActiveGate = new();

        private static readonly List<AppLogPipeline> ActivePipelines = [];

        private readonly Channel<AppLogEntry> _channel;

        private readonly IServiceProvider _services;

        private readonly IHttpContextAccessor? _httpContextAccessor;

        private readonly string? _applicationName;

        private readonly string _environment;

        private long _dropped;

        private long _window;

        private int _admitted;

        private long _overLimit;

        public AppLogPipeline(
            RkdAppLoggingOptions options,
            IHostEnvironment environment,
            IServiceProvider services,
            IHttpContextAccessor? httpContextAccessor = null,
            RkdHttpLoggingOptions? httpLoggingOptions = null)
        {
            Options = options;
            _services = services;
            _httpContextAccessor = httpContextAccessor;
            _applicationName = FirstNonEmpty(options.ApplicationName, httpLoggingOptions?.ApplicationName, environment.ApplicationName);
            _environment = environment.EnvironmentName;
            _window = CurrentWindow();

            _channel = Channel.CreateBounded<AppLogEntry>(new BoundedChannelOptions(Math.Max(1, options.QueueCapacity))
            {
                // The direct writes of WriteFatal read the queue too.
                SingleReader = false,
                SingleWriter = false,
                FullMode = BoundedChannelFullMode.DropWrite
            });

            lock (ActiveGate)
                ActivePipelines.Add(this);
        }

        public RkdAppLoggingOptions Options { get; }

        public ChannelReader<AppLogEntry> Reader => _channel.Reader;

        /// <summary>Whether the current flow is the writer's (its logs, and those of the sinks, are not captured).</summary>
        internal static bool Suppressed
        {
            get => SuppressedFlow.Value;
            set => SuppressedFlow.Value = value;
        }

        internal static AppLogPipeline[] Active
        {
            get
            {
                lock (ActiveGate)
                    return ActivePipelines.ToArray();
            }
        }

        public bool IsEnabled(LogLevel level) =>
            Options.Enabled && level != LogLevel.None && level >= Options.MinimumLevel && !SuppressedFlow.Value;

        public void Log<TState>(
            string category,
            LogLevel level,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string>? formatter,
            IExternalScopeProvider? scopes)
        {
            if (!IsEnabled(level))
                return;

            try
            {
                var message = formatter is not null ? formatter(state, exception) : state?.ToString();
                var entry = Create(category, level, eventId, message, exception);

                AddProperties(entry, state, scopes);

                // The template groups the occurrences better than the formatted message (which has the values).
                if (entry.MessageTemplate is not null && exception is null)
                    entry.Fingerprint = AppLogFingerprint.Compute(category, eventId.Id, entry.MessageTemplate, entry.Message, null);

                if (Options.Filter is { } filter && !filter(entry))
                    return;

                if (!Admit(level))
                    return;

                Options.Enrich?.Invoke(entry);
                Enqueue(entry);
            }
            catch
            {
                // Logging never breaks the application, not even a failing Filter or Enrich.
            }
        }

        /// <summary>Builds an entry with the data of the host and of the request that is running.</summary>
        internal AppLogEntry Create(string category, LogLevel level, EventId eventId, string? message, Exception? exception)
        {
            var entry = new AppLogEntry
            {
                LoggedAt = DateTimeOffset.UtcNow,
                ApplicationName = _applicationName,
                Environment = _environment,
                MachineName = System.Environment.MachineName,
                ProcessId = System.Environment.ProcessId,
                Level = level,
                Category = category,
                EventId = eventId.Id,
                EventName = eventId.Name,
                Message = AppLogText.Cut(AppLogText.Redact(message ?? string.Empty), Options.MaxMessageLength),
                TraceId = Activity.Current?.Id
            };

            if (exception is not null)
            {
                entry.Exception = AppLogText.Cut(AppLogText.Redact(SafeToString(exception)), Options.MaxExceptionLength);
                entry.ExceptionType = exception.GetType().FullName;
            }

            AddRequest(entry);

            entry.Fingerprint = AppLogFingerprint.Compute(entry.Category, entry.EventId, null, entry.Message, exception);

            return entry;
        }

        private void AddProperties<TState>(AppLogEntry entry, TState state, IExternalScopeProvider? scopes)
        {
            if (state is IEnumerable<KeyValuePair<string, object?>> pairs)
            {
                foreach (var (key, value) in pairs)
                {
                    if (key == OriginalFormat)
                        entry.MessageTemplate = value is string template ? AppLogText.Redact(template) : null;
                    else if (entry.Properties.Count < MaxProperties)
                        entry.Properties[key] = Simplify(value);
                }
            }

            scopes?.ForEachScope(static (scope, target) =>
            {
                if (scope is not IEnumerable<KeyValuePair<string, object?>> values)
                    return;

                foreach (var (key, value) in values)
                {
                    if (key != OriginalFormat && target.Properties.Count < MaxProperties && !target.Properties.ContainsKey(key))
                        target.Properties[key] = Simplify(value);
                }
            }, entry);
        }

        private void AddRequest(AppLogEntry entry)
        {
            try
            {
                if (_httpContextAccessor?.HttpContext is not { } context)
                    return;

                entry.TraceId ??= context.TraceIdentifier;
                entry.RequestMethod = context.Request.Method;
                entry.RequestPath = AppLogText.Cut(context.Request.PathBase.Add(context.Request.Path).Value, 2_048);
                entry.UserName = FindClaim(context.User, Options.UserNameClaimTypes);
            }
            catch
            {
                // A context that ended (a log written after the request, from a background task) has nothing to add.
            }
        }

        private static string? FindClaim(ClaimsPrincipal? user, string[] types)
        {
            if (user?.Identity?.IsAuthenticated != true)
                return null;

            foreach (var type in types)
            {
                if (user.FindFirst(type)?.Value is { Length: > 0 } value)
                    return value;
            }

            return null;
        }

        /// <summary>Values that serialize to JSON as they are (numbers, booleans) or as text.</summary>
        private static object? Simplify(object? value)
        {
            try
            {
                return value switch
                {
                    null => null,
                    string text => AppLogText.Cut(AppLogText.Redact(text), MaxPropertyLength),
                    bool or byte or sbyte or short or ushort or int or uint or long or ulong or decimal => value,
                    double number when double.IsFinite(number) => number,
                    float number when float.IsFinite(number) => number,
                    DateTime date => date.ToString("O", CultureInfo.InvariantCulture),
                    DateTimeOffset date => date.ToString("O", CultureInfo.InvariantCulture),
                    _ => AppLogText.Cut(AppLogText.Redact(Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty), MaxPropertyLength)
                };
            }
            catch
            {
                return value?.GetType().FullName;
            }
        }

        private static string SafeToString(Exception exception)
        {
            try
            {
                return exception.ToString();
            }
            catch
            {
                return $"{exception.GetType().FullName}: {exception.Message}";
            }
        }

        /// <summary>
        /// Counts the entry in the limit of the current minute. At the turn of the minute, the entries left out in the
        /// previous one are reported by one warning.
        /// </summary>
        private bool Admit(LogLevel level)
        {
            ReportOverLimit(onlyAtTheTurnOfTheMinute: true);

            if (Options.MaxEntriesPerMinute == 0 || level == LogLevel.Critical)
                return true;

            if (Interlocked.Increment(ref _admitted) <= Options.MaxEntriesPerMinute)
                return true;

            Interlocked.Increment(ref _overLimit);
            return false;
        }

        /// <summary>Queues the warning about the entries left out by the limit, if any.</summary>
        internal void ReportOverLimit(bool onlyAtTheTurnOfTheMinute)
        {
            var window = CurrentWindow();
            var current = Interlocked.Read(ref _window);

            if (window != current)
            {
                if (Interlocked.CompareExchange(ref _window, window, current) != current)
                    return;

                Interlocked.Exchange(ref _admitted, 0);
            }
            else if (onlyAtTheTurnOfTheMinute)
            {
                return;
            }

            var left = Interlocked.Exchange(ref _overLimit, 0);

            if (left == 0)
                return;

            var entry = Create(
                "Rkd.Scalar.AppLogging",
                LogLevel.Warning,
                new EventId(65, "AppLogLimitReached"),
                $"{left} application log entries were not written: more than {Options.MaxEntriesPerMinute} in one minute (AppLogging:MaxEntriesPerMinute).",
                null);

            entry.MessageTemplate = "{Count} application log entries were not written: more than {Limit} in one minute (AppLogging:MaxEntriesPerMinute).";
            entry.Fingerprint = AppLogFingerprint.Compute(entry.Category, entry.EventId, entry.MessageTemplate, entry.Message, null);
            entry.Properties["Count"] = left;
            entry.Properties["Limit"] = Options.MaxEntriesPerMinute;

            Enqueue(entry);
        }

        private static long CurrentWindow() => System.Environment.TickCount64 / 60_000;

        internal void Enqueue(AppLogEntry entry)
        {
            if (!_channel.Writer.TryWrite(entry))
                Interlocked.Increment(ref _dropped);
        }

        public long TakeDropped() => Interlocked.Exchange(ref _dropped, 0);

        /// <summary>
        /// Writes <paramref name="last"/> and what is still queued straight to the sinks, waiting at most
        /// <see cref="RkdAppLoggingOptions.ShutdownTimeout"/>: the application is about to stop.
        /// </summary>
        /// <returns>Whether at least one sink wrote the entries.</returns>
        internal bool WriteNow(AppLogEntry last)
        {
            IAppLogSink[] sinks;

            try
            {
                sinks = _services.GetServices<IAppLogSink>().ToArray();
            }
            catch
            {
                // The services are gone (the host was disposed): nothing to write with.
                return false;
            }

            if (sinks.Length == 0)
                return false;

            var entries = new List<AppLogEntry>();

            while (entries.Count < Options.QueueCapacity && _channel.Reader.TryRead(out var queued))
                entries.Add(queued);

            entries.Add(last);

            var batches = entries.Chunk(Math.Max(1, Options.BatchSize)).ToArray();
            var deadline = Stopwatch.StartNew();
            using var timeout = new CancellationTokenSource(Options.ShutdownTimeout);
            var written = false;

            foreach (var sink in sinks)
            {
                var remaining = Options.ShutdownTimeout - deadline.Elapsed;

                if (remaining <= TimeSpan.Zero)
                    break;

                try
                {
                    var write = Task.Run(async () =>
                    {
                        Suppressed = true;

                        foreach (var batch in batches)
                            await sink.WriteAsync(batch, timeout.Token);
                    });

                    if (write.Wait(remaining))
                        written = true;
                }
                catch
                {
                    // One sink failing does not stop the others.
                }
            }

            return written;
        }

        public void Dispose()
        {
            lock (ActiveGate)
                ActivePipelines.Remove(this);

            _channel.Writer.TryComplete();
        }

        private static string? FirstNonEmpty(params string?[] values) =>
            values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
    }
}
