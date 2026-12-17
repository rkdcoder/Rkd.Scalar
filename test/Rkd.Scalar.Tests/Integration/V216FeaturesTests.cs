using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Rkd.Scalar.Tests.Helpers;

namespace Rkd.Scalar.Tests.Integration
{
    /// <summary>Audiences per token (2.16).</summary>
    public class V216FeaturesTests
    {
        private static CancellationToken Ct => TestContext.Current.CancellationToken;

        private static readonly ClaimsIdentity User = new([new Claim(ClaimTypes.Name, "rodrigo")], "test");

        private static JwtOptions Hmac(Action<JwtOptions>? configure = null) => TestJwt.Options(o =>
        {
            o.Secret = new string('s', 32);
            o.AdditionalAudiences = ["admin"];
            configure?.Invoke(o);
        });

        private static JsonElement Payload(JwtToken token) =>
            JsonDocument.Parse(Base64UrlEncoder.Decode(token.AccessToken.Split('.')[1])).RootElement;

        [Fact]
        public async Task Audiences_ShouldReplaceTheConfiguredOnes_OnlyInThatToken()
        {
            var service = TestJwt.Service(Hmac(o => o.ExpirationInMinutes = 30));

            var one = await service.CreateTokenAsync(User, new JwtTokenSettings { Audiences = ["admin"] }, Ct);
            var many = await service.CreateTokenAsync(User, new JwtTokenSettings { Audiences = [" other ", "admin", "other"] }, Ct);

            Payload(one).GetProperty("aud").GetString().Should().Be("admin", "a single audience is a plain string");
            Payload(many).GetProperty("aud").EnumerateArray().Select(a => a.GetString()).Should().Equal("other", "admin");
            (one.ExpiresAt - one.IssuedAt).Should().Be(TimeSpan.FromMinutes(30));
        }

        [Fact]
        public async Task EverythingElse_ShouldKeepTheConfiguredAudiences()
        {
            var service = TestJwt.Service(Hmac());

            // Every way to call that compiled before 2.16 must keep compiling and meaning the same.
            JwtToken[] issued =
            [
                await service.CreateTokenAsync(User, cancellationToken: Ct),
                await service.CreateTokenAsync(User, null, Ct),
                await service.CreateTokenAsync(User, [], Ct),
                await service.CreateTokenAsync(new([new Claim("a", "b")]), cancellationToken: Ct),
                await service.CreateTokenAsync(User, TimeSpan.FromMinutes(1), cancellationToken: Ct),
                await service.CreateTokenAsync(User, DateTimeOffset.UtcNow.AddMinutes(1), cancellationToken: Ct),
                await service.CreateTokenAsync(User, new JwtTokenSettings(), Ct)
            ];

            foreach (var token in issued)
                Payload(token).GetProperty("aud").EnumerateArray().Select(a => a.GetString()).Should().Equal("audience", "admin");
        }

        [Fact]
        public async Task Settings_ShouldCombineAudiencesValidityAndClaims()
        {
            var service = TestJwt.Service(Hmac());
            var expiresAt = DateTimeOffset.UtcNow.AddMinutes(7);

            var lifetime = await service.CreateTokenAsync(
                User,
                new JwtTokenSettings
                {
                    Audiences = ["admin"],
                    Lifetime = TimeSpan.FromMinutes(2),
                    AdditionalClaims = [new Claim("scope", "read"), new Claim("aud", "attacker")]
                },
                Ct);
            var instant = await service.CreateTokenAsync(User, new JwtTokenSettings { ExpiresAt = expiresAt }, Ct);

            (lifetime.ExpiresAt - lifetime.IssuedAt).Should().Be(TimeSpan.FromMinutes(2));
            Payload(lifetime).GetProperty("scope").GetString().Should().Be("read");
            Payload(lifetime).GetProperty("aud").GetString().Should().Be("admin", "claims never override registered claims");
            instant.ExpiresAt.ToUnixTimeSeconds().Should().Be(expiresAt.ToUnixTimeSeconds());
        }

        [Fact]
        public async Task InvalidSettings_ShouldBeRefused()
        {
            var service = TestJwt.Service(Hmac());

            foreach (var audiences in new string[][] { [], [""], ["admin", " "] })
            {
                await FluentActions.Awaiting(() => service.CreateTokenAsync(User, new JwtTokenSettings { Audiences = audiences }, Ct))
                    .Should().ThrowAsync<ArgumentException>().WithMessage("*Audiences*");
            }

            await FluentActions.Awaiting(() => service.CreateTokenAsync(
                    User, new JwtTokenSettings { Lifetime = TimeSpan.FromMinutes(1), ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(1) }, Ct))
                .Should().ThrowAsync<ArgumentException>().WithMessage("*not both*");
            await FluentActions.Awaiting(() => service.CreateTokenAsync(User, new JwtTokenSettings { Lifetime = TimeSpan.Zero }, Ct))
                .Should().ThrowAsync<ArgumentOutOfRangeException>();
        }

        [Fact]
        public async Task CustomService_ShouldKeepWorking_AndRefuseAudiencesItDoesNotSupport()
        {
            IJwtTokenService legacy = new LegacyTokenService();

            (await legacy.CreateTokenAsync(User, new JwtTokenSettings { AdditionalClaims = [new Claim("a", "b")] }, Ct)).TokenId.Should().Be("1");
            await FluentActions.Awaiting(() => legacy.CreateTokenAsync(User, new JwtTokenSettings { Audiences = ["admin"] }, Ct))
                .Should().ThrowAsync<NotSupportedException>().WithMessage($"*{nameof(LegacyTokenService)}*");
            await FluentActions.Awaiting(() => legacy.CreateTokenAsync(
                    User, new JwtTokenSettings { Lifetime = TimeSpan.FromMinutes(1), ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(1) }, Ct))
                .Should().ThrowAsync<ArgumentException>();
        }

        [Fact]
        public async Task Api_ShouldSeparateTheEndpointsByAudience()
        {
            await using var app = await TestApp.StartAsync(
                scalar => scalar.WithBearerAuth<TestCredentials, FakeCredentialValidator>(Hmac()),
                app =>
                {
                    foreach (var audience in new[] { "audience", "admin" })
                        app.MapGet($"/{audience}", () => "ok").RequireAuthorization(Policy(audience));
                });

            var tokens = app.Services.GetRequiredService<IJwtTokenService>();

            async Task<HttpStatusCode> GetAsync(string path, params string[] audiences)
            {
                var token = await tokens.CreateTokenAsync(User, new JwtTokenSettings { Audiences = audiences }, Ct);
                var request = new HttpRequestMessage(HttpMethod.Get, path);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
                return (await app.Client.SendAsync(request, Ct)).StatusCode;
            }

            (await GetAsync("/admin", "admin")).Should().Be(HttpStatusCode.OK);
            (await GetAsync("/audience", "admin")).Should().Be(HttpStatusCode.Forbidden);
            (await GetAsync("/audience", "audience")).Should().Be(HttpStatusCode.OK);
            (await GetAsync("/admin", "audience")).Should().Be(HttpStatusCode.Forbidden);
            (await GetAsync("/admin", "another-api")).Should().Be(HttpStatusCode.Unauthorized, "the accepted audiences are the configured ones");
        }

        [Fact]
        public async Task ServiceTokens_ShouldUseTheAudiencesOfTheClient()
        {
            TestServer? server = null;

            await using var app = await TestApp.StartAsync(
                scalar => scalar.WithBearerAuth<TestCredentials, FakeCredentialValidator>(Hmac()),
                app =>
                {
                    server = (TestServer)app.Services.GetRequiredService<IServer>();
                    app.MapGet("/token", (ClaimsPrincipal user) => new Seen(
                            user.FindAll("aud").Select(c => c.Value).ToArray(),
                            long.Parse(user.FindFirst("exp")!.Value) - long.Parse(user.FindFirst("iat")!.Value)))
                        .RequireAuthorization(new AuthorizeAttribute { AuthenticationSchemes = RkdScalarAuthenticationSchemes.Bearer });
                },
                configureBuilder: builder =>
                {
                    void Add(string name, Action<RkdJwtTokenOptions>? configure) => builder.Services
                        .AddHttpClient(name, c => c.BaseAddress = new Uri("http://localhost"))
                        .ConfigurePrimaryHttpMessageHandler(() => server!.CreateHandler())
                        .AddRkdJwtToken(User, configure);

                    Add("configured", null);
                    Add("restricted", o => { o.Audiences.Add("admin"); o.Lifetime = TimeSpan.FromMinutes(5); });
                });

            var clients = app.Services.GetRequiredService<IHttpClientFactory>();

            (await clients.CreateClient("configured").GetFromJsonAsync<Seen>("/token", Ct))!.Audiences.Should().Equal("audience", "admin");
            (await clients.CreateClient("restricted").GetFromJsonAsync<Seen>("/token", Ct)).Should().BeEquivalentTo(new Seen(["admin"], 300));
        }

        [Fact]
        public void ServiceTokens_WithBlankAudience_ShouldFailAtStartup()
        {
            var act = () => new ServiceCollection().AddHttpClient("x").AddRkdJwtToken(User, o => o.Audiences.Add(" "));

            act.Should().Throw<ArgumentException>().WithMessage("*Audiences*");
        }

        private static AuthorizationPolicy Policy(string audience) =>
            new AuthorizationPolicyBuilder(RkdScalarAuthenticationSchemes.Bearer).RequireClaim("aud", audience).Build();

        private sealed record Seen(string[] Audiences, long Seconds);

        /// <summary>A service written against the contract of 2.10.</summary>
        private sealed class LegacyTokenService : IJwtTokenService
        {
            public Task<JwtToken> CreateTokenAsync(
                ClaimsIdentity identity,
                IEnumerable<Claim>? additionalClaims = null,
                CancellationToken cancellationToken = default) =>
                Task.FromResult(new JwtToken("legacy", "1", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddHours(1)));
        }
    }
}
