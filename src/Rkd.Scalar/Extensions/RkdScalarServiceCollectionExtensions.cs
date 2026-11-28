using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Rkd.Scalar;
using Rkd.Scalar.Infrastructure;
using Rkd.Scalar.Modules;
using Rkd.Scalar.OpenApi;
using Rkd.Scalar.OpenApi.XmlComments;

namespace Microsoft.Extensions.DependencyInjection
{
    /// <summary>
    /// Registers Rkd.Scalar in an <see cref="IServiceCollection"/>.
    /// </summary>
    public static class RkdScalarServiceCollectionExtensions
    {
        /// <summary>
        /// Registers OpenAPI (with XML comments) and returns the Rkd.Scalar fluent builder.
        /// </summary>
        /// <param name="services">The application services.</param>
        /// <param name="configuration">The application configuration, used by the section-based features.</param>
        public static RkdScalarBuilder AddRkdScalar(
            this IServiceCollection services,
            IConfiguration configuration)
        {
            ArgumentNullException.ThrowIfNull(services);
            ArgumentNullException.ThrowIfNull(configuration);

            services.AddOpenApi();

            var registry = new ScalarFeatureRegistry();

            services.AddSingleton(registry);

            // XML comments for every OpenAPI document (see XmlDocumentationProvider for why this is done at runtime).
            services.AddSingleton<XmlDocumentationProvider>();
            services.ConfigureAll<OpenApiOptions>(options =>
            {
                options.AddOperationTransformer<XmlCommentOperationTransformer>();
                options.AddSchemaTransformer<XmlCommentSchemaTransformer>();

                // IFormFile as "format: binary" (file inputs in Scalar) for every document.
                options.AddDocumentTransformer<FormFileSchemaTransformer>();
            });

            // Routes of [ApiModule] controllers (global template / versioning-aware default): applied as soon as the
            // controller models exist, so the binding inference of ASP.NET Core sees them, and again by the convention.
            services.TryAddEnumerable(ServiceDescriptor.Transient<IApplicationModelProvider, ApiModuleApplicationModelProvider>());
            services.Configure<MvcOptions>(options => options.Conventions.Add(new ApiModuleConvention(registry)));

            // Invalid attribute routes stop the application at startup, explained, instead of a 500 on every endpoint
            // (WithRouteValidation): while the controllers are built and, for the rest, once the pipeline is built.
            services.TryAddEnumerable(ServiceDescriptor.Transient<IApplicationModelProvider, RouteValidationApplicationModelProvider>());
            services.AddTransient<IStartupFilter, RouteValidationStartupFilter>();

            // The only Rkd.Scalar scheme is the default when the application chose none, also when it registers schemes
            // of its own (DefaultSchemePostConfigure); without it, a plain [Authorize] would answer 500.
            services.TryAddEnumerable(ServiceDescriptor.Singleton<IPostConfigureOptions<AuthenticationOptions>, DefaultSchemePostConfigure>());

            return new RkdScalarBuilder(services, configuration, registry);
        }
    }
}
