using System.Net;
using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Rkd.Scalar.AppLogging;
using Rkd.Scalar.HttpLogging;
using Rkd.Scalar.Security.Jwt;
using Rkd.Scalar.Tests.Helpers;

namespace Rkd.Scalar.Tests.Integration
{
    /// <summary>
    /// 2.15.0: the log queues count what they drop when full, the HTTP log redacts the exception and the Referer and does
    /// not capture the bodies of sensitive endpoints, and the JWT signing key resolver is protected from random <c>kid</c>s
    /// (concurrent lookups limited, pause after a failure, tokens the validation rejects anyway never looked up).
    /// </summary>
    public class V215FeaturesTests
    {
        private static CancellationToken Ct => TestContext.Current.CancellationToken;

        // ---- Log queues ----

        [Fact]
        public void HttpLogQueue_ShouldCountTheEntriesDroppedWhenFull()
        {
            var queue = new HttpLogQueue(new RkdHttpLoggingOptions { QueueCapacity = 2 });

            for (var i = 0; i < 5; i++)
                queue.Enqueue(new HttpLogEntry { Path = "/items/" + i });

            queue.TakeDropped().Should().Be(3, "DropWrite answers true to TryWrite also when it drops the entry");
            queue.TakeDropped().Should().Be(0);
            queue.Reader.Count.Should().Be(2);
        }

        // ---- HTTP log ----

        private static async Task<(TestApp App, MemoryHttpLogSink Sink)> StartHttpLogAsync(Action<WebApplication> endpoints)
        {
            var sink = new MemoryHttpLogSink();
            var app = await TestApp.StartAsync(scalar => scalar.WithHttpLogSink(_ => sink), endpoints);

            return (app, sink);
        }

        [Fact]
        public async Task HttpLog_ShouldRedactCredentialsInTheException()
        {
            var (app, sink) = await StartHttpLogAsync(app => app.MapGet("/connect", string () =>
                throw new InvalidOperationException("Cannot open Server=db;User Id=app;Password=hunter2; with Bearer abcdefghijklmnop")));
            await using var _ = app;

            try
            {
                await app.Client.GetAsync("/connect", Ct);
            }
            catch (Exception)
            {
                // Without problem details, the test server may rethrow the exception.
            }

            var entry = await sink.WaitForAsync(e => e.Path == "/connect");

            entry.Exception.Should().Contain("InvalidOperationException")
                .And.Contain("Password=[REDACTED]")
                .And.Contain("Bearer [REDACTED]")
                .And.NotContain("hunter2")
                .And.NotContain("abcdefghijklmnop");
        }

        [Fact]
        public async Task HttpLog_ShouldRedactTheQueryStringOfTheReferer()
        {
            var (app, sink) = await StartHttpLogAsync(app => app.MapGet("/page", () => "ok"));
            await using var _ = app;

            var request = new HttpRequestMessage(HttpMethod.Get, "/page");
            request.Headers.TryAddWithoutValidation("Referer", "https://app.example/callback?state=1&access_token=secret-token#section");
            (await app.Client.SendAsync(request, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

            var entry = await sink.WaitForAsync(e => e.Path == "/page");

            entry.Referer.Should().Be("https://app.example/callback?state=1&access_token=[REDACTED]");
            entry.RequestHeaders["Referer"].Should().Be("https://app.example/callback?state=1&access_token=[REDACTED]");
        }

        [Theory]
        [InlineData("https://app.example/list?page=2", "https://app.example/list?page=2")]
        [InlineData("https://app.example/list", "https://app.example/list")]
        [InlineData("https://app.example/list?", "https://app.example/list?")]
        [InlineData("https://app.example/list#token=abc", "https://app.example/list")]
        [InlineData("/relative?Token=abc&x", "/relative?Token=[REDACTED]&x=")]
        public async Task RedactUrl_ShouldKeepUrlsWithoutCredentialsAsTheyAre(string url, string expected)
        {
            var (app, _) = await StartHttpLogAsync(_ => { });
            await using var __ = app;

            var middleware = ActivatorUtilities.CreateInstance<HttpLoggingMiddleware>(app.Services, (RequestDelegate)(_ => Task.CompletedTask));

            middleware.RedactUrl(url).Should().Be(expected);
        }

        [Fact]
        public void RequestCapture_ShouldKeepNothing_OnceTheEndpointIsSensitive()
        {
            var body = Encoding.UTF8.GetBytes("""{"password":"hunter2"}""");
            var sensitive = false;
            var capture = new CapturingRequestStream(new MemoryStream(body), 1024, () => sensitive);

            capture.ReadByte();             // read before routing: captured for now
            sensitive = true;               // routing found a [SensitiveHttpLog] endpoint
            capture.CopyTo(Stream.Null);

            capture.Capture.GetTextAndRelease().Should().BeNull("what was captured before is discarded too");
            capture.Capture.Total.Should().Be(body.Length);
        }

        [Fact]
        public async Task ResponseCapture_ShouldNotCapture_WhenTheDecisionSaysNo()
        {
            var output = new MemoryStream();
            var capture = new CapturingResponseBody(new StreamResponseBodyFeature(output), 1024, () => false);

            await capture.WriteAsync(Encoding.UTF8.GetBytes("""{"token":"plain-token"}"""), Ct);

            capture.Captured.Should().BeFalse();
            capture.Capture.GetTextAndRelease().Should().BeNull();
            capture.Size.Should().Be(23);
            output.Length.Should().Be(23, "the response itself is written");
        }

        [Fact]
        public void BoundedCapture_ShouldStillCaptureAfterRelease()
        {
            var capture = new BoundedCapture(16);
            capture.Append("first"u8);
            capture.Release();
            capture.Append("second"u8);

            capture.GetTextAndRelease().Should().Be("second", "a released capture starts from scratch");
        }

        // ---- JWT signing key resolver ----

        private sealed class GatedResolver : IJwtSigningKeyResolver
        {
            public TaskCompletionSource Gate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

            public int Calls;

            public bool Fail { get; set; }

            public HashSet<string> Known { get; } = [];

            public async Task<IEnumerable<JwtSigningKey>> ResolveAsync(JwtSigningKeyContext context, CancellationToken cancellationToken)
            {
                Interlocked.Increment(ref Calls);
                await Gate.Task;

                if (Fail)
                    throw new InvalidOperationException("database down");

                return context.KeyId is { } kid && Known.Contains(kid)
                    ? [new JwtSigningKey(new SymmetricSecurityKey(new byte[32]) { KeyId = kid })]
                    : [];
            }
        }

        private sealed class ManualTime : TimeProvider
        {
            public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;

            public override DateTimeOffset GetUtcNow() => Now;
        }

        private static JwtSigningKeyCache Cache(GatedResolver resolver, int maxConcurrentLookups = 4, TimeProvider? time = null)
        {
            var services = new ServiceCollection().AddScoped<IJwtSigningKeyResolver>(_ => resolver).BuildServiceProvider();

            return new JwtSigningKeyCache(
                services.GetRequiredService<IServiceScopeFactory>(),
                new JwtSigningKeyResolverOptions { MaxConcurrentLookups = maxConcurrentLookups },
                NullLogger<JwtSigningKeyCache>.Instance,
                time);
        }

        private static Task<IReadOnlyList<SecurityKey>> Keys(JwtSigningKeyCache cache, string kid) =>
            cache.GetKeysAsync(new JwtSigningKeyContext(kid, "issuer", "HS256"), CancellationToken.None);

        [Fact]
        public async Task Resolver_ShouldRunAtMostMaxConcurrentLookups_WhateverTheKid()
        {
            var resolver = new GatedResolver { Known = { "a", "b" } };
            using var cache = Cache(resolver, maxConcurrentLookups: 1);

            var first = Keys(cache, "a");                     // takes the only slot and waits for the store
            var second = await Keys(cache, "b");              // waits for a slot, then gives up

            second.Should().BeEmpty();
            resolver.Calls.Should().Be(1, "the second kid never reached the store");

            resolver.Gate.SetResult();
            (await first).Should().ContainSingle();

            (await Keys(cache, "b")).Should().ContainSingle("a kid rejected for lack of a slot is not remembered");
            resolver.Calls.Should().Be(2);
        }

        [Fact]
        public async Task Resolver_ShouldPauseAfterAFailure()
        {
            var time = new ManualTime();
            var resolver = new GatedResolver { Fail = true, Known = { "c" } };
            resolver.Gate.SetResult();
            using var cache = Cache(resolver, time: time);

            (await Keys(cache, "a")).Should().BeEmpty();
            (await Keys(cache, "b")).Should().BeEmpty();
            resolver.Calls.Should().Be(1, "the store that just failed is left alone");

            resolver.Fail = false;
            time.Now += JwtSigningKeyCache.FailurePause + TimeSpan.FromSeconds(1);

            (await Keys(cache, "c")).Should().ContainSingle();
            resolver.Calls.Should().Be(2);
        }

        [Fact]
        public void WithJwtSigningKeyResolver_ShouldRejectAZeroLimit()
        {
            var act = () => TestApp.StartAsync(scalar => scalar
                .WithJwtSigningKeyResolver<StoreKeyResolver>(o => o.MaxConcurrentLookups = 0)).GetAwaiter().GetResult();

            act.Should().Throw<ArgumentOutOfRangeException>().WithMessage("*MaxConcurrentLookups*");
        }

        private static JsonWebToken Jwt(string issuer, string algorithm = SecurityAlgorithms.EcdsaSha256, DateTime? expires = null)
        {
            var key = algorithm == SecurityAlgorithms.EcdsaSha256
                ? (SecurityKey)new ECDsaSecurityKey(ECDsa.Create(ECCurve.NamedCurves.nistP256)) { KeyId = "k" }
                : new SymmetricSecurityKey(new byte[32]) { KeyId = "k" };

            var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
            {
                Issuer = issuer,
                Audience = "audience",
                NotBefore = (expires ?? DateTime.UtcNow.AddMinutes(5)).AddHours(-1),
                Expires = expires ?? DateTime.UtcNow.AddMinutes(5),
                SigningCredentials = new SigningCredentials(key, algorithm)
            });

            return new JsonWebToken(token);
        }

        private static TokenValidationParameters Parameters(Action<TokenValidationParameters>? configure = null)
        {
            var parameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidIssuer = "https://issuer.example",
                ValidAlgorithms = [SecurityAlgorithms.EcdsaSha256],
                ValidateLifetime = true,
                ClockSkew = TimeSpan.FromSeconds(30)
            };

            configure?.Invoke(parameters);
            return parameters;
        }

        [Fact]
        public void CheapChecks_ShouldOnlyRejectWhatTheValidationRejectsAnyway()
        {
            RkdJsonWebTokenHandler.FailsCheapChecks(Jwt("https://issuer.example"), "https://issuer.example", Parameters()).Should().BeFalse();
            RkdJsonWebTokenHandler.FailsCheapChecks(Jwt("https://issuer.example/"), "https://issuer.example/", Parameters()).Should().BeFalse("never stricter than the validation");

            RkdJsonWebTokenHandler.FailsCheapChecks(Jwt("https://other"), "https://other", Parameters()).Should().BeTrue("issuer");
            RkdJsonWebTokenHandler.FailsCheapChecks(Jwt("https://issuer.example", SecurityAlgorithms.HmacSha256), "https://issuer.example", Parameters()).Should().BeTrue("algorithm");
            RkdJsonWebTokenHandler.FailsCheapChecks(Jwt("https://issuer.example", expires: DateTime.UtcNow.AddMinutes(-5)), "https://issuer.example", Parameters()).Should().BeTrue("expired");
            RkdJsonWebTokenHandler.FailsCheapChecks(Jwt("https://issuer.example", expires: DateTime.UtcNow.AddSeconds(-10)), "https://issuer.example", Parameters()).Should().BeFalse("within the clock skew");

            // Your own validators, issuers from keys or from a configuration manager: left to the validation.
            RkdJsonWebTokenHandler.FailsCheapChecks(Jwt("https://other"), "https://other", Parameters(p => p.ValidateIssuer = false)).Should().BeFalse();
            RkdJsonWebTokenHandler.FailsCheapChecks(Jwt("https://other"), "https://other", Parameters(p => p.IssuerValidator = (issuer, _, _) => issuer)).Should().BeFalse();
            RkdJsonWebTokenHandler.FailsCheapChecks(Jwt("https://other"), "https://other", Parameters(p => p.ValidIssuer = null)).Should().BeFalse();
            RkdJsonWebTokenHandler.FailsCheapChecks(Jwt("https://issuer.example", SecurityAlgorithms.HmacSha256), "https://issuer.example", Parameters(p => p.ValidAlgorithms = null)).Should().BeFalse();
            RkdJsonWebTokenHandler.FailsCheapChecks(Jwt("https://issuer.example", expires: DateTime.UtcNow.AddMinutes(-5)), "https://issuer.example", Parameters(p => p.ValidateLifetime = false)).Should().BeFalse();
        }

        [Fact]
        public async Task TokensOfAnotherIssuer_ShouldNotReachTheKeyStore()
        {
            var store = new KeyStore();
            var key = new ECDsaSecurityKey(ECDsa.Create(ECCurve.NamedCurves.nistP256)) { KeyId = "k1" };
            store.Keys["k1"] = new JwtSigningKey(key);

            await using var app = await TestApp.StartAsync(
                scalar => scalar
                    .WithJwtSigningKeyResolver<StoreKeyResolver>()
                    .WithBearerAuth(TestJwt.Options(o => o.Secret = new string('s', 32))),
                app => app.MapGet("/me", () => "me").RequireAuthorization(),
                configureBuilder: builder => builder.Services.AddSingleton(store));

            async Task<HttpStatusCode> GetAsync(string issuer)
            {
                var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
                {
                    Issuer = issuer,
                    Audience = "audience",
                    Expires = DateTime.UtcNow.AddMinutes(5),
                    SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.EcdsaSha256)
                });

                var request = new HttpRequestMessage(HttpMethod.Get, "/me");
                request.Headers.Authorization = new("Bearer", token);

                return (await app.Client.SendAsync(request, Ct)).StatusCode;
            }

            (await GetAsync("someone-else")).Should().Be(HttpStatusCode.Unauthorized);
            store.Lookups.Should().BeEmpty("the issuer is wrong whatever the key");

            (await GetAsync("issuer")).Should().Be(HttpStatusCode.OK);
            store.Lookups["k1"].Should().Be(1);
        }
    }

    /// <summary>The queue of the application log: in the collection of the tests that use every running pipeline.</summary>
    [Collection(nameof(AppLoggingFatalCollection))]
    public class V215AppLogQueueTests
    {
        [Fact]
        public void AppLogPipeline_ShouldCountTheEntriesDroppedWhenFull()
        {
            using var pipeline = new AppLogPipeline(
                new RkdAppLoggingOptions { QueueCapacity = 2 },
                new HostingEnvironment { ApplicationName = "tests", EnvironmentName = "Testing" },
                new ServiceCollection().BuildServiceProvider());

            for (var i = 0; i < 5; i++)
                pipeline.Enqueue(new AppLogEntry { Message = "entry " + i });

            pipeline.TakeDropped().Should().Be(3);
            pipeline.Reader.Count.Should().Be(2);
        }
    }
}
