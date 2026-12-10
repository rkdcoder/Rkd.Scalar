namespace Rkd.Scalar
{
    /// <summary>
    /// Cache and protection settings of <see cref="IJwtSigningKeyResolver"/>.
    /// </summary>
    public sealed class JwtSigningKeyResolverOptions
    {
        /// <summary>How long resolved keys are reused before the resolver is called again. Defaults to 10 minutes.</summary>
        public TimeSpan KeyCacheDuration { get; set; } = TimeSpan.FromMinutes(10);

        /// <summary>
        /// How long a <c>kid</c> the resolver did not find stays rejected without calling it again, protecting the
        /// key store from tokens with random <c>kid</c> values. Defaults to 30 seconds; <see cref="TimeSpan.Zero"/>
        /// looks it up on every request.
        /// </summary>
        public TimeSpan UnknownKeyCacheDuration { get; set; } = TimeSpan.FromSeconds(30);

        /// <summary>
        /// How many lookups of <c>kid</c> values not in the cache may call the resolver at the same time, whatever the
        /// <c>kid</c>. Defaults to 4.
        /// </summary>
        /// <remarks>
        /// The <c>kid</c> comes from a token not validated yet: without a limit, tokens with random <c>kid</c> values would
        /// become as many concurrent queries to the key store. A lookup waits up to 2 seconds for a free slot; after that
        /// the token is rejected (401) without calling the resolver. The <c>kid</c> is not remembered, so a valid one works
        /// on the next request. Keys already in the cache never wait. After a failure of the resolver, the lookups also
        /// pause for 5 seconds.
        /// </remarks>
        public int MaxConcurrentLookups { get; set; } = 4;
    }
}
