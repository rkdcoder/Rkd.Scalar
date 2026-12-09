using Microsoft.Extensions.Logging;

namespace Rkd.Scalar.AppLogging
{
    /// <summary>
    /// Logging provider of <c>WithAppLogging()</c>: hands the logs to <see cref="AppLogPipeline"/>, which queues them for
    /// the <see cref="IAppLogSink"/>s. Filtered per category with the alias <c>RkdDatabase</c>
    /// (<c>"Logging": { "RkdDatabase": { "LogLevel": { ... } } }</c>).
    /// </summary>
    [ProviderAlias("RkdDatabase")]
    internal sealed class RkdDatabaseLoggerProvider : ILoggerProvider, ISupportExternalScope
    {
        private readonly AppLogPipeline _pipeline;

        private IExternalScopeProvider? _scopes;

        public RkdDatabaseLoggerProvider(AppLogPipeline pipeline)
        {
            _pipeline = pipeline;
        }

        public ILogger CreateLogger(string categoryName) => new Logger(categoryName, this);

        public void SetScopeProvider(IExternalScopeProvider scopeProvider) => _scopes = scopeProvider;

        public void Dispose()
        {
        }

        private sealed class Logger(string category, RkdDatabaseLoggerProvider provider) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull =>
                provider._scopes?.Push(state);

            public bool IsEnabled(LogLevel logLevel) => provider._pipeline.IsEnabled(logLevel);

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                provider._pipeline.Log(category, logLevel, eventId, state, exception, formatter, provider._scopes);
        }
    }
}
