using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Rkd.Scalar.Infrastructure
{
    /// <summary>
    /// Makes the only Rkd.Scalar authentication scheme (Bearer, Basic or API Key) the default one when the application did
    /// not choose any.
    /// <para>
    /// ASP.NET Core adopts the only registered scheme as the default by itself, and until now that was what made a plain
    /// <c>[Authorize]</c> work with <c>WithBearerAuth</c>. As soon as the application registers a scheme of its own (for a
    /// policy of its own), there is no default any more: every plain <c>[Authorize]</c> answers 500 ("No
    /// authenticationScheme was specified, and there was no DefaultChallengeScheme found"), even with valid credentials.
    /// </para>
    /// <para>
    /// Runs after every <c>Configure</c>, so a default chosen by the application (<c>AddAuthentication("scheme")</c>,
    /// <c>AddAuthentication(o =&gt; ...)</c>) or by <c>WithDefaultAuthenticationScheme</c> is never touched. With two or more
    /// Rkd.Scalar schemes the choice is the application's (<c>WithDefaultAuthenticationScheme</c>);
    /// <see cref="AuthenticationDefaultGuard"/> warns at startup when it is missing.
    /// </para>
    /// </summary>
    internal sealed class DefaultSchemePostConfigure(ScalarFeatureRegistry registry) : IPostConfigureOptions<AuthenticationOptions>
    {
        public void PostConfigure(string? name, AuthenticationOptions options)
        {
            if (options.DefaultScheme is not null
                || options.DefaultAuthenticateScheme is not null
                || options.DefaultChallengeScheme is not null)
                return;

            if (registry.AuthenticationSchemes.Count == 1)
                options.DefaultScheme = registry.AuthenticationSchemes[0];
        }
    }
}
