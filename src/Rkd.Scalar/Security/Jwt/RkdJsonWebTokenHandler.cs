using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Rkd.Scalar.Security.Jwt
{
    /// <summary>
    /// Token handler of the Bearer scheme: maps the standard claim names back to <see cref="System.Security.Claims.ClaimTypes"/>
    /// and, when an <see cref="IJwtSigningKeyResolver"/> is registered, resolves the validation keys by <c>kid</c>
    /// asynchronously before validating (the synchronous <c>IssuerSigningKeyResolver</c> cannot query a database).
    /// </summary>
    internal sealed class RkdJsonWebTokenHandler : JsonWebTokenHandler
    {
        private readonly JwtSigningKeyCache? _keys;

        private readonly bool _requireBoundIssuer;

        public RkdJsonWebTokenHandler(JwtSigningKeyCache? keys, bool requireBoundIssuer)
        {
            _keys = keys;
            _requireBoundIssuer = requireBoundIssuer;

            MapInboundClaims = true;

            foreach (var (standard, dotnet) in JwtClaimNames.Inbound)
                InboundClaimTypeMap[standard] = dotnet;
        }

        public override async Task<TokenValidationResult> ValidateTokenAsync(string token, TokenValidationParameters validationParameters)
        {
            if (_keys is null || validationParameters is null || !CanReadToken(token))
                return await base.ValidateTokenAsync(token, validationParameters);

            JsonWebToken jwt;

            try
            {
                jwt = ReadJsonWebToken(token);
            }
            catch (Exception)
            {
                return await base.ValidateTokenAsync(token, validationParameters);
            }

            var issuer = jwt.TryGetPayloadValue<string>(JwtRegisteredClaimNames.Iss, out var iss) ? iss : null;

            // A token the validation rejects anyway does not reach the key store.
            IReadOnlyList<SecurityKey> resolved = FailsCheapChecks(jwt, issuer, validationParameters)
                ? []
                : await _keys.GetKeysAsync(new JwtSigningKeyContext(jwt.Kid, issuer, jwt.Alg), CancellationToken.None);

            var parameters = validationParameters.Clone();
            var configured = new List<SecurityKey>();

            if (validationParameters.IssuerSigningKey is not null)
                configured.Add(validationParameters.IssuerSigningKey);

            if (validationParameters.IssuerSigningKeys is not null)
                configured.AddRange(validationParameters.IssuerSigningKeys);

            parameters.IssuerSigningKeys = configured.Concat(resolved).ToList();

            var resolvedKeys = new HashSet<SecurityKey>(resolved, ReferenceEqualityComparer.Instance);

            parameters.IssuerSigningKeyValidator = (key, securityToken, _) =>
            {
                if (!_keys.IsAllowed(key, securityToken.Issuer, _requireBoundIssuer, resolvedKeys.Contains(key)))
                    return false;

                // Keeps the original checks: your own IssuerSigningKeyValidator or the key lifetime validation.
                Validators.ValidateIssuerSecurityKey(key, securityToken, validationParameters);
                return true;
            };

            return await base.ValidateTokenAsync(token, parameters);
        }

        /// <summary>
        /// Whether the validation rejects <paramref name="jwt"/> whatever its key: an algorithm out of
        /// <c>ValidAlgorithms</c>, an issuer out of <c>ValidIssuer</c>/<c>ValidIssuers</c>, an expired token. Only the
        /// default checks are repeated; with your own validator (or issuers from a configuration manager) the check is
        /// left to the validation.
        /// </summary>
        internal static bool FailsCheapChecks(JsonWebToken jwt, string? issuer, TokenValidationParameters parameters)
        {
            if (parameters.AlgorithmValidator is null &&
                parameters.ValidAlgorithms is { } algorithms && algorithms.Any() &&
                !algorithms.Contains(jwt.Alg, StringComparer.Ordinal))
            {
                return true;
            }

            if (parameters.ValidateIssuer &&
                parameters.IssuerValidator is null &&
                parameters.IssuerValidatorUsingConfiguration is null &&
                parameters.ConfigurationManager is null)
            {
                var validIssuers = (parameters.ValidIssuers ?? []).Append(parameters.ValidIssuer)
                    .Where(valid => !string.IsNullOrEmpty(valid))
                    .ToList();

                // A trailing slash is tolerated: never stricter than the validation.
                if (validIssuers.Count > 0 &&
                    (issuer is null || !validIssuers.Any(valid => string.Equals(valid!.TrimEnd('/'), issuer.TrimEnd('/'), StringComparison.Ordinal))))
                {
                    return true;
                }
            }

            return parameters.ValidateLifetime &&
                   parameters.LifetimeValidator is null &&
                   jwt.ValidTo != DateTime.MinValue &&
                   DateTime.UtcNow - jwt.ValidTo > parameters.ClockSkew;
        }
    }
}
