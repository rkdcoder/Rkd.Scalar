using System.Collections.Concurrent;
using System.Net;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Rkd.Scalar.HttpLogging;
using Rkd.Scalar.Logging;
using Rkd.Scalar.Tests.Helpers;

namespace Rkd.Scalar.Tests.Integration
{
    /// <summary>Fails a number of calls (with the exception given), then writes to <see cref="Written"/>.</summary>
    public sealed class FlakyHttpLogSink(int failures, Func<Exception> exception) : IHttpLogSink
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public ConcurrentQueue<HttpLogEntry> Written { get; } = new();

        public Task WriteAsync(IReadOnlyList<HttpLogEntry> entries, CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref _calls) <= failures)
                throw exception();

            foreach (var entry in entries)
                Written.Enqueue(entry);

            return Task.CompletedTask;
        }
    }

    public class LogResilienceTests
    {
        private static CancellationToken Ct => TestContext.Current.CancellationToken;

        private static async Task WaitUntilAsync(Func<bool> condition)
        {
            for (var i = 0; i < 200 && !condition(); i++)
                await Task.Delay(25);

            condition().Should().BeTrue("the condition should be met within 5 seconds");
        }

        private static Task<TestApp> StartAsync(Action<RkdScalarBuilder> configure) =>
            TestApp.StartAsync(configure, app => app.MapGet("/items/{id:int}", (int id) => new { id }));

        [Fact]
        public async Task FailingSink_ShouldBePaused_WhileTheOthersKeepWriting()
        {
            var failing = new FailingHttpLogSink();
            var memory = new MemoryHttpLogSink();
            await using var app = await StartAsync(scalar => scalar
                .WithHttpLogSink(_ => failing)
                .WithHttpLogSink(_ => memory));

            for (var i = 0; i < 5; i++)
            {
                (await app.Client.GetAsync($"/items/{i}", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
                await memory.WaitForAsync(e => e.Path == $"/items/{i}");
            }

            failing.Calls.Should().Be(1, "after the first failure the sink is paused for 30 seconds");
        }

        [Fact]
        public async Task EverySinkPaused_ShouldKeepTheEntriesQueued_UntilTheSinkComesBack()
        {
            var flaky = new FlakyHttpLogSink(1, () => new InvalidOperationException("database down"));
            await using var app = await StartAsync(scalar => scalar
                .WithHttpLogging(o => o.FailurePause = TimeSpan.FromMilliseconds(500))
                .WithHttpLogSink(_ => flaky));

            await app.Client.GetAsync("/items/1", Ct);
            await WaitUntilAsync(() => flaky.Calls == 1);

            // Logged while the only sink is paused: waits in the queue instead of being lost.
            await app.Client.GetAsync("/items/2", Ct);
            await WaitUntilAsync(() => flaky.Written.Any(e => e.Path == "/items/2"));

            flaky.Written.Should().NotContain(e => e.Path == "/items/1", "the batch of the failure is discarded");
            flaky.Calls.Should().Be(2);
        }

        [Fact]
        public async Task TransientFailure_ShouldBeRetriedOnce_WithoutPausing()
        {
            var flaky = new FlakyHttpLogSink(1, () => new TimeoutException("slow database"));
            await using var app = await StartAsync(scalar => scalar
                .WithHttpLogging(o => o.TransientRetryDelay = TimeSpan.FromMilliseconds(10))
                .WithHttpLogSink(_ => flaky));

            await app.Client.GetAsync("/items/1", Ct);
            await WaitUntilAsync(() => flaky.Written.Any(e => e.Path == "/items/1"));

            await app.Client.GetAsync("/items/2", Ct);
            await WaitUntilAsync(() => flaky.Written.Any(e => e.Path == "/items/2"));

            flaky.Calls.Should().Be(3, "one failure, its retry, then the next batch");
        }

        [Theory]
        [InlineData(1, 30)]
        [InlineData(2, 60)]
        [InlineData(4, 240)]
        [InlineData(5, 300)]
        [InlineData(40, 300)]
        public void Pause_ShouldDoubleUpToTheMaximum(int failures, int seconds)
        {
            var writer = new HttpLogWriterService(
                new HttpLogQueue(new RkdHttpLoggingOptions()),
                [],
                new RkdHttpLoggingOptions(),
                NullLogger<HttpLogWriterService>.Instance);

            writer.PauseAfter(failures).Should().Be(TimeSpan.FromSeconds(seconds));
        }

        [Fact]
        public void Transient_ShouldBeRecognizedInTheInnerExceptions()
        {
            LogWriterService<HttpLogEntry, IHttpLogSink>.IsTransient(new InvalidOperationException("x", new TimeoutException())).Should().BeTrue();
            LogWriterService<HttpLogEntry, IHttpLogSink>.IsTransient(new InvalidOperationException("x")).Should().BeFalse();
        }
    }

    public class LogRetentionTests
    {
        private static CancellationToken Ct => TestContext.Current.CancellationToken;

        private sealed class FakeRetentionTask(Func<int, LogPurgeResult> run) : ILogRetentionTask
        {
            private int _runs;

            public int Runs => Volatile.Read(ref _runs);

            public string Name => "fake";

            public RkdLogRetentionOptions Options { get; } = new() { Days = 7, FirstRunDelay = TimeSpan.FromMilliseconds(10) };

            public Task<LogPurgeResult> PurgeAsync(CancellationToken cancellationToken) =>
                Task.FromResult(run(Interlocked.Increment(ref _runs)));
        }

        [Fact]
        public async Task Task_ShouldRunAfterTheFirstDelay_AndAFailureShouldNotStopTheApplication()
        {
            var ok = new FakeRetentionTask(_ => new LogPurgeResult(10, false, false));
            var failing = new FakeRetentionTask(_ => throw new InvalidOperationException("database down"));

            await using var app = await TestApp.StartAsync(scalar => scalar
                .WithLogRetention(_ => ok)
                .WithLogRetention(_ => failing));

            for (var i = 0; i < 200 && (ok.Runs == 0 || failing.Runs == 0); i++)
                await Task.Delay(25, Ct);

            ok.Runs.Should().Be(1);
            failing.Runs.Should().Be(1);
            app.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>().OfType<LogRetentionService>()
                .Should().ContainSingle("one service runs every task");
        }

        [Fact]
        public void FirstDelay_ShouldBeBetweenOneAndTenMinutes_AndNeverLongerThanTheInterval()
        {
            for (var i = 0; i < 100; i++)
            {
                LogRetentionService.FirstDelay(TimeSpan.FromHours(1)).Should()
                    .BeGreaterThanOrEqualTo(TimeSpan.FromMinutes(1)).And.BeLessThanOrEqualTo(TimeSpan.FromMinutes(10));
                LogRetentionService.FirstDelay(TimeSpan.FromMinutes(2)).Should().BeLessThanOrEqualTo(TimeSpan.FromMinutes(2));
            }
        }

        [Theory]
        [InlineData(0, 5000, 60)]
        [InlineData(7, 0, 60)]
        [InlineData(7, 100_001, 60)]
        [InlineData(7, 5000, 30)]
        public void Validate_ShouldRefuseValuesOutOfRange(int days, int batch, int intervalSeconds)
        {
            var options = new RkdLogRetentionOptions { Days = days, BatchSize = batch, Interval = TimeSpan.FromSeconds(intervalSeconds) };

            var act = () => options.Validate("HttpLogging:Postgres:Retention");

            act.Should().Throw<InvalidOperationException>().WithMessage("HttpLogging:Postgres:Retention:*");
        }

        [Fact]
        public void Validate_ShouldAcceptRetentionOff() =>
            new RkdLogRetentionOptions { BatchSize = 0 }.Invoking(o => o.Validate("x")).Should().NotThrow();
    }
}
