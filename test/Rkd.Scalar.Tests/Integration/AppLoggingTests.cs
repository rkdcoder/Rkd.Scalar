using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Rkd.Scalar.AppLogging;
using Rkd.Scalar.Logging;
using Rkd.Scalar.Tests.Helpers;

namespace Rkd.Scalar.Tests.Integration
{
    public sealed class MemoryAppLogSink : IAppLogSink
    {
        public ConcurrentQueue<AppLogEntry> Entries { get; } = new();

        public Task WriteAsync(IReadOnlyList<AppLogEntry> entries, CancellationToken cancellationToken)
        {
            foreach (var entry in entries)
                Entries.Enqueue(entry);

            return Task.CompletedTask;
        }

        public async Task<AppLogEntry> WaitForAsync(Func<AppLogEntry, bool> match)
        {
            for (var i = 0; i < 200; i++)
            {
                var found = Entries.FirstOrDefault(match);

                if (found is not null)
                    return found;

                await Task.Delay(25);
            }

            throw new TimeoutException("The application log entry was not written.");
        }
    }

    /// <summary>A sink that logs on every write: its logs must never come back to the sinks.</summary>
    public sealed class SelfLoggingAppLogSink(ILogger<SelfLoggingAppLogSink> logger, MemoryAppLogSink inner) : IAppLogSink
    {
        public Task WriteAsync(IReadOnlyList<AppLogEntry> entries, CancellationToken cancellationToken)
        {
            logger.LogWarning("Writing {Count} entries.", entries.Count);
            return inner.WriteAsync(entries, cancellationToken);
        }
    }

    public class AppLoggingTests
    {
        private static CancellationToken Ct => TestContext.Current.CancellationToken;

        private static async Task<(TestApp App, MemoryAppLogSink Sink)> StartAsync(
            Action<RkdScalarBuilder>? configure = null,
            Action<WebApplication>? endpoints = null,
            IDictionary<string, string?>? settings = null)
        {
            var sink = new MemoryAppLogSink();

            var app = await TestApp.StartAsync(
                scalar =>
                {
                    scalar.WithAppLogSink(_ => sink);
                    configure?.Invoke(scalar);
                },
                app =>
                {
                    app.MapGet("/boom", string () => throw new InvalidOperationException("kaboom"));
                    app.MapGet("/warn/{id:int}", (int id, ILogger<AppLoggingTests> logger) =>
                    {
                        logger.LogWarning("Order {OrderId} is late", id);
                        return "ok";
                    });
                    app.MapGet("/info", (ILogger<AppLoggingTests> logger) =>
                    {
                        logger.LogInformation("Just information");
                        return "ok";
                    });
                    endpoints?.Invoke(app);
                },
                settings: settings);

            return (app, sink);
        }

        [Fact]
        public async Task UnhandledException_ShouldBeLogged_WithTheTraceIdOfTheResponse()
        {
            var http = new MemoryHttpLogSink();
            var (app, sink) = await StartAsync(scalar => scalar.WithProblemDetails().WithHttpLogSink(_ => http));
            await using var _ = app;

            var response = await app.Client.GetAsync("/boom", Ct);
            response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);

            using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
            var traceId = problem.RootElement.GetProperty("traceId").GetString();

            var entry = await sink.WaitForAsync(e => e.Level == LogLevel.Error && e.ExceptionType == typeof(InvalidOperationException).FullName);
            var request = await http.WaitForAsync(e => e.Path == "/boom");

            entry.TraceId.Should().Be(traceId).And.Be(request.TraceId, "the application log, the HTTP log and the response share the traceId");
            entry.Exception.Should().Contain("kaboom").And.Contain(nameof(InvalidOperationException));
            entry.RequestMethod.Should().Be("GET");
            entry.RequestPath.Should().Be("/boom");
            entry.Fingerprint.Should().MatchRegex("^[0-9a-f]{16}$");
            entry.Environment.Should().Be("Testing");
            entry.ProcessId.Should().Be(Environment.ProcessId);
            entry.MachineName.Should().Be(Environment.MachineName);
        }

        [Fact]
        public async Task Warning_ShouldKeepTheTemplateAndTheValues_AndTheSameFingerprintForEveryOccurrence()
        {
            var (app, sink) = await StartAsync();
            await using var _ = app;

            await app.Client.GetAsync("/warn/41", Ct);
            await app.Client.GetAsync("/warn/42", Ct);

            var first = await sink.WaitForAsync(e => e.Message == "Order 41 is late");
            var second = await sink.WaitForAsync(e => e.Message == "Order 42 is late");

            first.MessageTemplate.Should().Be("Order {OrderId} is late");
            first.Properties["OrderId"].Should().Be(41);
            first.Category.Should().Be(typeof(AppLoggingTests).FullName);
            first.Level.Should().Be(LogLevel.Warning);
            second.Fingerprint.Should().Be(first.Fingerprint, "the template, not the values, identifies the problem");
            first.Properties.Should().ContainKey("RequestPath", "the values of the logging scopes are kept too");
        }

        [Fact]
        public async Task Information_ShouldNotBeWrittenByDefault_ButFollowTheMinimumLevel()
        {
            var (app, sink) = await StartAsync();
            await using (app)
            {
                await app.Client.GetAsync("/info", Ct);
                await app.Client.GetAsync("/warn/1", Ct);
                await sink.WaitForAsync(e => e.Message == "Order 1 is late");
            }

            sink.Entries.Should().NotContain(e => e.Message == "Just information");

            var (verbose, verboseSink) = await StartAsync(settings: new Dictionary<string, string?> { ["AppLogging:MinimumLevel"] = "Information" });
            await using var _ = verbose;

            await verbose.Client.GetAsync("/info", Ct);

            await verboseSink.WaitForAsync(e => e.Message == "Just information");
        }

        [Fact]
        public async Task Credentials_ShouldBeRedacted()
        {
            var (app, sink) = await StartAsync(endpoints: web => web.MapGet("/leak", (ILogger<AppLoggingTests> logger) =>
            {
                logger.LogWarning("Connection failed: Host=db;Username=app;Password=s3cr3t!;Database=x");
                logger.LogWarning("Call with {Header}", "Bearer eyJhbGciOiJIUzI1NiJ9.payload.signature");
                return "ok";
            }));
            await using var _ = app;

            await app.Client.GetAsync("/leak", Ct);

            var connection = await sink.WaitForAsync(e => e.Message.StartsWith("Connection failed", StringComparison.Ordinal));
            var header = await sink.WaitForAsync(e => e.MessageTemplate == "Call with {Header}");

            connection.Message.Should().Contain("Password=***").And.NotContain("s3cr3t");
            header.Message.Should().Be("Call with Bearer ***");
            header.Properties["Header"].Should().Be("Bearer ***");
        }

        [Theory]
        [InlineData("Host=x;Password=abc;Port=1", "Host=x;Password=***;Port=1")]
        [InlineData("""{"user":"a","password":"abc","x":1}""", """{"user":"a","password":***,"x":1}""")]
        [InlineData("https://h/api?api_key=123&q=1", "https://h/api?api_key=***&q=1")]
        [InlineData("client_secret: 'abc def'", "client_secret: ***")]
        [InlineData("Authorization: Basic dXNlcjpwYXNzd29yZA==", "Authorization: Basic ***")]
        [InlineData("token expired at 10:00", "token expired at 10:00")]
        public void Redact_ShouldHideTheValuesOfCredentialsOnly(string text, string expected) =>
            LogText.Redact(text).Should().Be(expected);

        [Fact]
        public void Cut_ShouldNotSplitASurrogatePair()
        {
            LogText.Cut("ab😀cd", 3).Should().Be("ab…");
            LogText.Cut("abc", 3).Should().Be("abc");
        }

        [Fact]
        public void Fingerprint_ShouldIgnoreTheMessage_ButNotTheExceptionTypeOrThrowSite()
        {
            static Exception Throw(string message)
            {
                try
                {
                    throw new InvalidOperationException(message);
                }
                catch (Exception exception)
                {
                    return exception;
                }
            }

            static Exception ThrowOther()
            {
                try
                {
                    throw new ArgumentException("other");
                }
                catch (Exception exception)
                {
                    return exception;
                }
            }

            var a = AppLogFingerprint.Compute("C", 1, null, "m1", Throw("order 1"));
            var b = AppLogFingerprint.Compute("C", 2, null, "m2", Throw("order 2"));
            var c = AppLogFingerprint.Compute("C", 1, null, "m1", ThrowOther());
            var d = AppLogFingerprint.Compute("C", 1, "T {X}", "T 1", null);
            var e = AppLogFingerprint.Compute("C", 1, "T {X}", "T 2", null);

            a.Should().Be(b);
            a.Should().NotBe(c);
            d.Should().Be(e);
        }

        [Fact]
        public async Task LogsOfTheSinks_ShouldNeverReachTheSinks()
        {
            var memory = new MemoryAppLogSink();
            await using var app = await TestApp.StartAsync(
                scalar => scalar.WithAppLogSink(services => new SelfLoggingAppLogSink(
                    services.GetRequiredService<ILogger<SelfLoggingAppLogSink>>(), memory)),
                web => web.MapGet("/warn", (ILogger<AppLoggingTests> logger) =>
                {
                    logger.LogWarning("From the application");
                    return "ok";
                }));

            await app.Client.GetAsync("/warn", Ct);
            await memory.WaitForAsync(e => e.Message == "From the application");
            await Task.Delay(300, Ct);

            memory.Entries.Should().NotContain(e => e.Category == typeof(SelfLoggingAppLogSink).FullName);
        }

        [Fact]
        public async Task EntriesOverTheLimit_ShouldBeCountedInOneWarning()
        {
            var (app, sink) = await StartAsync(
                scalar => scalar.WithAppLogging(o => o.MaxEntriesPerMinute = 3),
                web => web.MapGet("/flood", (ILogger<AppLoggingTests> logger) =>
                {
                    for (var i = 0; i < 10; i++)
                        logger.LogWarning("Flood {Index}", i);

                    logger.LogCritical("Critical is always written");
                    return "ok";
                }));

            await app.Client.GetAsync("/flood", Ct);
            await sink.WaitForAsync(e => e.Message == "Critical is always written");
            await app.DisposeAsync();

            var flood = sink.Entries.Where(e => e.MessageTemplate == "Flood {Index}").ToList();
            var limits = sink.Entries.Where(e => e.EventName == "AppLogLimitReached").ToList();

            // At the turn of a minute the count starts again: whatever the timing, every entry is written or counted.
            limits.Should().NotBeEmpty().And.OnlyContain(e => e.Level == LogLevel.Warning);
            (flood.Count + limits.Sum(e => (long)e.Properties["Count"]!)).Should().Be(10);
            flood.Count.Should().BeLessThan(10);
        }

        [Fact]
        public async Task FilterAndEnrich_ShouldBeApplied()
        {
            var (app, sink) = await StartAsync(scalar => scalar.WithAppLogging(o =>
            {
                o.Filter = entry => !entry.Message.Contains("41", StringComparison.Ordinal);
                o.Enrich = entry => entry.Properties["tenant"] = "acme";
            }));
            await using var _ = app;

            await app.Client.GetAsync("/warn/41", Ct);
            await app.Client.GetAsync("/warn/42", Ct);

            var entry = await sink.WaitForAsync(e => e.Message == "Order 42 is late");

            entry.Properties["tenant"].Should().Be("acme");
            sink.Entries.Should().NotContain(e => e.Message == "Order 41 is late");
        }

        [Fact]
        public async Task Disabled_ShouldWriteNothing_AndNeedNoSink()
        {
            await using var app = await TestApp.StartAsync(
                scalar => scalar.WithAppLogging(),
                web => web.MapGet("/warn", (ILogger<AppLoggingTests> logger) =>
                {
                    logger.LogWarning("Nobody listens");
                    return "ok";
                }),
                settings: new Dictionary<string, string?> { ["AppLogging:Enabled"] = "false" });

            var response = await app.Client.GetAsync("/warn", Ct);

            response.StatusCode.Should().Be(HttpStatusCode.OK);
            app.Services.GetRequiredService<AppLogPipeline>().Reader.Count.Should().Be(0);
        }

        [Fact]
        public void EnabledWithoutSink_ShouldFailAtStartup()
        {
            var act = () => TestApp.StartAsync(scalar => scalar.WithAppLogging()).GetAwaiter().GetResult();

            act.Should().Throw<InvalidOperationException>().WithMessage("*no destination*");
        }

        [Fact]
        public async Task ApplicationName_ShouldComeFromTheHttpLog_WhenNotSet()
        {
            var http = new MemoryHttpLogSink();
            var (app, sink) = await StartAsync(
                scalar => scalar.WithHttpLogSink(_ => http),
                settings: new Dictionary<string, string?> { ["HttpLogging:ApplicationName"] = "orders-api" });
            await using var _ = app;

            await app.Client.GetAsync("/warn/7", Ct);

            (await sink.WaitForAsync(e => e.Message == "Order 7 is late")).ApplicationName.Should().Be("orders-api");
        }
    }

    /// <summary><see cref="RkdAppLogging.WriteFatal"/> writes to every running host: these tests run alone.</summary>
    [CollectionDefinition(nameof(AppLoggingFatalCollection), DisableParallelization = true)]
    public sealed class AppLoggingFatalCollection;

    [Collection(nameof(AppLoggingFatalCollection))]
    public class AppLoggingFatalTests
    {
        [Fact]
        public async Task WriteFatal_ShouldWriteStraightToTheSinks_WithWhatIsStillQueued()
        {
            var sink = new MemoryAppLogSink();
            await using var app = await TestApp.StartAsync(scalar => scalar.WithAppLogSink(_ => sink));

            var written = RkdAppLogging.WriteFatal(new InvalidOperationException("startup failed"), "The application failed to start.");

            written.Should().BeTrue();

            var fatal = sink.Entries.Should().ContainSingle(e => e.Category == "Rkd.Scalar.Fatal").Subject;
            fatal.Level.Should().Be(LogLevel.Critical);
            fatal.Message.Should().Be("The application failed to start.");
            fatal.Exception.Should().Contain("startup failed");
        }

        [Fact]
        public async Task WriteFatal_ShouldReturnFalse_WhenNoSinkWrites()
        {
            await using var app = await TestApp.StartAsync(
                scalar => scalar.WithAppLogSink(_ => new FailingAppLogSink()));

            RkdAppLogging.WriteFatal(new InvalidOperationException("x")).Should().BeFalse();
        }

        private sealed class FailingAppLogSink : IAppLogSink
        {
            public Task WriteAsync(IReadOnlyList<AppLogEntry> entries, CancellationToken cancellationToken) =>
                throw new InvalidOperationException("database down");
        }
    }
}
