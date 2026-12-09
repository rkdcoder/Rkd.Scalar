using Rkd.Scalar.Features;

namespace Rkd.Scalar.Infrastructure
{
    internal sealed class ScalarFeatureRegistry
    {
        public List<IScalarFeature> Features { get; } = new();

        /// <summary>
        /// Authentication schemes registered through the builder, in registration order.
        /// </summary>
        public List<string> AuthenticationSchemes { get; } = new();

        /// <summary>
        /// When <see langword="true"/>, security requirements are written per operation
        /// (only on endpoints that require authorization) instead of globally.
        /// </summary>
        public bool OperationLevelSecurity { get; set; }

        /// <summary>
        /// When <see langword="true"/> (default), XML documentation comments are applied to the OpenAPI documents.
        /// </summary>
        public bool XmlComments { get; set; } = true;

        /// <summary>
        /// When <see langword="true"/> (default), the endpoints are built once at startup and an invalid attribute route
        /// stops the application with an explanation (<see cref="RouteTemplateValidation"/>).
        /// </summary>
        public bool RouteValidation { get; set; } = true;

        /// <summary>
        /// Paths where <c>UseRkdScalar</c> mapped the documentation (Scalar prefix, start of the OpenAPI pattern); empty
        /// when it mapped nothing. Endpoints of the application under them are reported at startup.
        /// </summary>
        public HashSet<string> DocumentationPaths { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Global options of <see cref="ApiModuleAttribute"/> controllers.
        /// </summary>
        public ApiModuleOptions ApiModules { get; } = new();

        /// <summary>
        /// Options passed to <c>UseRkdScalar</c>. Available once the application pipeline is built.
        /// </summary>
        public RkdScalarOptions Options { get; set; } = new();

        /// <summary>
        /// Customizations of the Bearer scheme (<c>ConfigureJwtBearer</c>), applied after Rkd.Scalar's settings
        /// regardless of the order of the builder calls.
        /// </summary>
        public List<Action<Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerOptions>> JwtBearerConfigurations { get; } = new();

        /// <summary>Whether an <see cref="IJwtSigningKeyResolver"/> was registered.</summary>
        public bool HasJwtSigningKeyResolver { get; set; }

        /// <summary>Paths whose bodies are never written to the HTTP log (e.g. the login endpoint).</summary>
        public HashSet<string> SensitivePaths { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Options of <c>WithHttpLogging</c>, once enabled.</summary>
        public RkdHttpLoggingOptions? HttpLogging { get; set; }

        /// <summary>Options of <c>WithAppLogging</c>, once enabled.</summary>
        public RkdAppLoggingOptions? AppLogging { get; set; }

        /// <summary>Whether the service that runs the log retention tasks was registered.</summary>
        public bool LogRetention { get; set; }

        public void AddAuthenticationScheme(string scheme)
        {
            if (!AuthenticationSchemes.Contains(scheme))
                AuthenticationSchemes.Add(scheme);
        }
    }
}
