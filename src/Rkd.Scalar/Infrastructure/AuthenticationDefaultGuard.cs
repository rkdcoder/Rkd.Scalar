using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Rkd.Scalar.Infrastructure
{
    /// <summary>
    /// Warns at startup about endpoints whose authorization depends on a default authentication scheme that does not exist.
    /// <para>
    /// A policy that names no scheme (a plain <c>[Authorize]</c>, <c>RequireAuthorization()</c>, the fallback policy)
    /// authenticates with the default scheme and challenges or forbids with the default challenge scheme. Without one, every
    /// request to the endpoint answers 500 ("No authenticationScheme was specified, and there was no DefaultChallengeScheme
    /// found"), even with valid credentials, and nothing says so before the first request. It happens with two or more
    /// registered schemes and no default: two Rkd.Scalar schemes without <c>WithDefaultAuthenticationScheme</c>, or a scheme
    /// of the application next to them (the only Rkd.Scalar scheme becomes the default by itself, see
    /// <see cref="DefaultSchemePostConfigure"/>).
    /// </para>
    /// <para>
    /// Never throws: the other endpoints of those applications work, and keep working. Runs when the pipeline is built, when
    /// every endpoint is known, whatever <c>WithRouteValidation</c> and <c>RkdScalar:Enabled</c> say.
    /// </para>
    /// </summary>
    internal static class AuthenticationDefaultGuard
    {
        internal const string LoggerCategory = "Rkd.Scalar.Authentication";

        private const int ExamplesInTheMessage = 3;

        public static void WarnAboutEndpointsWithoutDefaultScheme(IServiceProvider services)
        {
            try
            {
                Check(services);
            }
            catch (Exception exception)
            {
                // A diagnostic: whatever goes wrong here (a custom policy provider, a route table that failed) is reported by
                // the code that owns it, on the requests.
                services.GetService<ILoggerFactory>()?.CreateLogger(LoggerCategory).LogDebug(exception,
                    "Rkd.Scalar: the default authentication scheme could not be checked at startup.");
            }
        }

        private static void Check(IServiceProvider services)
        {
            if (services.GetService<IAuthenticationSchemeProvider>() is not { } schemeProvider
                || services.GetService<IAuthorizationPolicyProvider>() is not { } policyProvider
                || services.GetService<EndpointDataSource>() is not { } dataSource)
                return;

            if (schemeProvider.GetDefaultChallengeSchemeAsync().GetAwaiter().GetResult() is not null)
                return;

            var dependent = new List<string>();

            foreach (var endpoint in dataSource.Endpoints)
            {
                if (DependsOnTheDefaultScheme(endpoint, policyProvider))
                    dependent.Add(endpoint.DisplayName ?? endpoint.ToString() ?? "(endpoint)");
            }

            if (dependent.Count == 0)
                return;

            var schemes = schemeProvider.GetAllSchemesAsync().GetAwaiter().GetResult().Select(scheme => scheme.Name).ToList();
            var examples = string.Join(", ", dependent.Take(ExamplesInTheMessage).Select(name => $"'{name}'"));

            if (dependent.Count > ExamplesInTheMessage)
                examples += $" and {dependent.Count - ExamplesInTheMessage} more";

            services.GetService<ILoggerFactory>()?.CreateLogger(LoggerCategory).LogWarning(
                "Rkd.Scalar: {Count} endpoint(s) require authorization without naming an authentication scheme ({Endpoints}), " +
                "but there is no default authentication scheme (registered schemes: {Schemes}). Every request to them will answer 500 " +
                "(\"No authenticationScheme was specified, and there was no DefaultChallengeScheme found\"), even with valid " +
                "credentials. Call WithDefaultAuthenticationScheme() to accept every Rkd.Scalar scheme, choose one with " +
                "AddAuthentication(\"scheme\"), or name the schemes in the policy (AddAuthenticationSchemes, " +
                "[Authorize(AuthenticationSchemes = ...)]).",
                dependent.Count, examples, schemes.Count == 0 ? "none" : string.Join(", ", schemes));
        }

        /// <summary>The same policy the authorization middleware builds for the endpoint, and whether it names no scheme.</summary>
        private static bool DependsOnTheDefaultScheme(Endpoint endpoint, IAuthorizationPolicyProvider policyProvider)
        {
            if (endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null)
                return false;

            AuthorizationPolicy? policy;

            try
            {
                policy = AuthorizationPolicy.CombineAsync(
                        policyProvider,
                        endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>(),
                        endpoint.Metadata.GetOrderedMetadata<AuthorizationPolicy>())
                    .GetAwaiter().GetResult();
            }
            catch (InvalidOperationException)
            {
                return false;   // e.g. a policy name that does not exist: ASP.NET Core reports it on the request
            }

            return policy is not null && policy.AuthenticationSchemes.Count == 0;
        }
    }
}
