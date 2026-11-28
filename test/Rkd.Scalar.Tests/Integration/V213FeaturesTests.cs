using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Rkd.Scalar.Tests.Helpers;

namespace Rkd.Scalar.Tests.Integration
{
    /// <summary>
    /// The default authentication scheme (2.13.0): the only Rkd.Scalar scheme is the default also when the application
    /// registers a scheme of its own (before, every plain [Authorize] answered 500, even with a valid token), a default chosen
    /// by the application is kept, and endpoints that need a default that does not exist are reported at startup.
    /// </summary>
    public class V213FeaturesTests
    {
        private const string OwnScheme = "Own";
        private const string OwnPolicy = "OwnOnly";

        private static CancellationToken Ct => TestContext.Current.CancellationToken;

        private static readonly JwtOptions HmacOptions = new()
        {
            Secret = new string('s', 32),
            Issuer = "issuer",
            Audience = "audience",
            ExpirationInMinutes = 10
        };

        /// <summary>A scheme of the application: <c>Authorization: Own ok</c>.</summary>
        private sealed class OwnHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
            : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
        {
            protected override Task<AuthenticateResult> HandleAuthenticateAsync()
            {
                if (Request.Headers.Authorization.ToString() != $"{OwnScheme} ok")
                    return Task.FromResult(AuthenticateResult.NoResult());

                var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, "own")], OwnScheme);
                return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), OwnScheme)));
            }
        }

        private static void AddOwnScheme(WebApplicationBuilder builder, string? defaultScheme = null)
        {
            var authentication = defaultScheme is null
                ? builder.Services.AddAuthentication()
                : builder.Services.AddAuthentication(defaultScheme);

            authentication.AddScheme<AuthenticationSchemeOptions, OwnHandler>(OwnScheme, null);

            builder.Services.AddAuthorization(options => options.AddPolicy(OwnPolicy, policy => policy
                .AddAuthenticationSchemes(OwnScheme)
                .RequireAuthenticatedUser()));
        }

        private static void MapEndpoints(WebApplication app)
        {
            app.MapGet("/secure", (HttpContext ctx) => ctx.User.Identity!.Name ?? "anonymous").RequireAuthorization();
            app.MapGet("/own", (HttpContext ctx) => ctx.User.Identity!.Name ?? "anonymous").RequireAuthorization(OwnPolicy);
            app.MapGet("/public", () => "ok").AllowAnonymous();
        }

        private static async Task<string> TokenAsync() =>
            (await TestJwt.Service(HmacOptions).CreateTokenAsync(
                new ClaimsIdentity([new Claim(ClaimTypes.Name, "jwt-user")], "test"), cancellationToken: Ct)).AccessToken;

        private static async Task<HttpStatusCode> GetAsync(TestApp app, string path, string? scheme = null, string? value = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);

            if (scheme is not null)
                request.Headers.Authorization = new(scheme, value);

            return (await app.Client.SendAsync(request, Ct)).StatusCode;
        }

        private static string? DefaultScheme(TestApp app) =>
            app.Services.GetRequiredService<IOptions<AuthenticationOptions>>().Value.DefaultScheme;

        private static List<string> DefaultSchemeWarnings(CollectingLoggerProvider logs) =>
            logs.Entries
                .Where(entry => entry.Level == LogLevel.Warning && entry.Message.Contains("there is no default authentication scheme"))
                .Select(entry => entry.Message)
                .ToList();

        [Fact]
        public async Task OnlyRkdScheme_IsTheDefault_AlsoWithASchemeOfTheApplication()
        {
            await using var app = await TestApp.StartAsync(
                scalar => scalar.WithBearerAuth(HmacOptions),
                MapEndpoints,
                configureBuilder: builder => AddOwnScheme(builder));

            DefaultScheme(app).Should().Be(RkdScalarAuthenticationSchemes.Bearer);

            (await GetAsync(app, "/secure")).Should().Be(HttpStatusCode.Unauthorized);
            (await GetAsync(app, "/secure", "Bearer", "not-a-jwt")).Should().Be(HttpStatusCode.Unauthorized);
            (await GetAsync(app, "/secure", "Bearer", await TokenAsync())).Should().Be(HttpStatusCode.OK);

            // The scheme of the application opens only the policy that names it.
            (await GetAsync(app, "/secure", OwnScheme, "ok")).Should().Be(HttpStatusCode.Unauthorized);
            (await GetAsync(app, "/own", OwnScheme, "ok")).Should().Be(HttpStatusCode.OK);
            (await GetAsync(app, "/own", "Bearer", await TokenAsync())).Should().Be(HttpStatusCode.Unauthorized);
        }

        [Fact]
        public async Task OnlyRkdScheme_IsTheDefault_WhenAlone()
        {
            await using var app = await TestApp.StartAsync(scalar => scalar.WithBearerAuth(HmacOptions), MapEndpoints);

            DefaultScheme(app).Should().Be(RkdScalarAuthenticationSchemes.Bearer);
            (await GetAsync(app, "/secure", "Bearer", await TokenAsync())).Should().Be(HttpStatusCode.OK);
        }

        [Fact]
        public async Task DefaultChosenByTheApplication_IsKept()
        {
            await using var app = await TestApp.StartAsync(
                scalar => scalar.WithBearerAuth(HmacOptions),
                MapEndpoints,
                configureBuilder: builder => AddOwnScheme(builder, defaultScheme: OwnScheme));

            DefaultScheme(app).Should().Be(OwnScheme);
            (await GetAsync(app, "/secure", OwnScheme, "ok")).Should().Be(HttpStatusCode.OK);
            (await GetAsync(app, "/secure", "Bearer", await TokenAsync())).Should().Be(HttpStatusCode.Unauthorized);
        }

        [Fact]
        public async Task DefaultAuthenticationScheme_IsKept_WithASchemeOfTheApplication()
        {
            await using var app = await TestApp.StartAsync(
                scalar => scalar.WithBearerAuth(HmacOptions).WithDefaultAuthenticationScheme(),
                MapEndpoints,
                configureBuilder: builder => AddOwnScheme(builder));

            DefaultScheme(app).Should().Be(RkdScalarAuthenticationSchemes.Default);
            (await GetAsync(app, "/secure")).Should().Be(HttpStatusCode.Unauthorized);
            (await GetAsync(app, "/secure", "Bearer", await TokenAsync())).Should().Be(HttpStatusCode.OK);
            (await GetAsync(app, "/own", OwnScheme, "ok")).Should().Be(HttpStatusCode.OK);
        }

        /// <summary>Two Rkd.Scalar schemes and no default: the choice is the application's, so nothing is chosen.</summary>
        [Fact]
        public async Task TwoRkdSchemesWithoutDefault_NothingIsChosen_AndTheStartupWarns()
        {
            var logs = new CollectingLoggerProvider();

            await using var app = await TestApp.StartAsync(
                scalar => scalar.WithBearerAuth(HmacOptions).WithApiKeyAuth(),
                MapEndpoints,
                settings: new Dictionary<string, string?> { ["ApiKeys:0"] = "key-1" },
                configureBuilder: builder =>
                {
                    builder.Logging.AddProvider(logs);
                    AddOwnScheme(builder);
                });

            DefaultScheme(app).Should().BeNull();

            // The application starts and what does not depend on the default keeps working.
            (await GetAsync(app, "/public")).Should().Be(HttpStatusCode.OK);
            (await GetAsync(app, "/own", OwnScheme, "ok")).Should().Be(HttpStatusCode.OK);

            DefaultSchemeWarnings(logs).Should().ContainSingle()
                .Which.Should().Contain("/secure")
                .And.Contain(RkdScalarAuthenticationSchemes.Bearer)
                .And.Contain(RkdScalarAuthenticationSchemes.ApiKey)
                .And.Contain(OwnScheme)
                .And.Contain("WithDefaultAuthenticationScheme()")
                .And.NotContain("/own")
                .And.NotContain("/public");
        }

        [Fact]
        public async Task NoWarning_WhenEveryEndpointNamesItsSchemes()
        {
            var logs = new CollectingLoggerProvider();

            await using var app = await TestApp.StartAsync(
                scalar => scalar.WithBearerAuth(HmacOptions).WithApiKeyAuth(),
                app =>
                {
                    app.MapGet("/bearer", () => "ok")
                        .RequireAuthorization(new AuthorizeAttribute { AuthenticationSchemes = RkdScalarAuthenticationSchemes.Bearer });
                    app.MapGet("/public", () => "ok").AllowAnonymous();
                },
                settings: new Dictionary<string, string?> { ["ApiKeys:0"] = "key-1" },
                configureBuilder: builder => builder.Logging.AddProvider(logs));

            DefaultSchemeWarnings(logs).Should().BeEmpty();
            (await GetAsync(app, "/bearer", "Bearer", await TokenAsync())).Should().Be(HttpStatusCode.OK);
        }

        [Fact]
        public async Task NoWarning_WithADefault()
        {
            var logs = new CollectingLoggerProvider();

            await using var app = await TestApp.StartAsync(
                scalar => scalar.WithBearerAuth(HmacOptions).WithApiKeyAuth().WithDefaultAuthenticationScheme(),
                MapEndpoints,
                settings: new Dictionary<string, string?> { ["ApiKeys:0"] = "key-1" },
                configureBuilder: builder =>
                {
                    builder.Logging.AddProvider(logs);
                    AddOwnScheme(builder);
                });

            DefaultSchemeWarnings(logs).Should().BeEmpty();
        }

        [Fact]
        public async Task FallbackPolicyWithoutSchemes_IsReported()
        {
            var logs = new CollectingLoggerProvider();

            await using var app = await TestApp.StartAsync(
                scalar => scalar.WithBearerAuth(HmacOptions).WithApiKeyAuth(),
                app => app.MapGet("/everything", () => "ok"),
                settings: new Dictionary<string, string?> { ["ApiKeys:0"] = "key-1" },
                configureBuilder: builder =>
                {
                    builder.Logging.AddProvider(logs);
                    builder.Services.AddAuthorization(options => options.FallbackPolicy =
                        new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
                });

            DefaultSchemeWarnings(logs).Should().ContainSingle().Which.Should().Contain("/everything");
        }
    }
}
