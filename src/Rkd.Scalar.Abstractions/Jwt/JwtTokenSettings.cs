using System.Security.Claims;

namespace Rkd.Scalar
{
    /// <summary>
    /// What changes in one token created by <see cref="IJwtTokenService"/>. Everything left out uses the configured
    /// value (<c>JwtOptions</c>).
    /// </summary>
    /// <remarks>
    /// A struct on purpose: with a class, existing calls that pass <see langword="null"/> claims
    /// (<c>CreateTokenAsync(identity, null, ct)</c>) would become ambiguous and stop compiling.
    /// </remarks>
    /// <example>
    /// <code>
    /// await tokens.CreateTokenAsync(identity, new JwtTokenSettings { Audiences = ["my-admin"] }, ct);
    /// </code>
    /// </example>
    public readonly struct JwtTokenSettings
    {
        /// <summary>
        /// Audiences written to <c>aud</c>, instead of <c>JwtOptions.Audience</c> and <c>AdditionalAudiences</c>.
        /// <see langword="null"/> uses the configured ones; an empty list is refused, so no token is valid everywhere by mistake.
        /// </summary>
        /// <remarks>
        /// It may be an audience this application does not accept (a token for another API). The audiences accepted
        /// when validating are always the configured ones.
        /// </remarks>
        public IReadOnlyCollection<string>? Audiences { get; init; }

        /// <summary>How long the token is valid, down to whole seconds. Do not combine with <see cref="ExpiresAt"/>.</summary>
        public TimeSpan? Lifetime { get; init; }

        /// <summary>When the token expires (fractions of a second are dropped). Do not combine with <see cref="Lifetime"/>.</summary>
        public DateTimeOffset? ExpiresAt { get; init; }

        /// <summary>Extra claims appended to the token.</summary>
        public IEnumerable<Claim>? AdditionalClaims { get; init; }
    }
}
