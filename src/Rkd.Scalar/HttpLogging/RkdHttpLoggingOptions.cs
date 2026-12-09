using Microsoft.AspNetCore.Http;

namespace Rkd.Scalar
{
    /// <summary>
    /// Options of <c>WithHttpLogging()</c>. Bound from the <c>HttpLogging</c> configuration section when it exists,
    /// then changed by the code passed to <c>WithHttpLogging</c>.
    /// </summary>
    /// <example>
    /// <code>
    /// "HttpLogging": {
    ///   "MaxBodyBytes": 32768,
    ///   "ExcludedPaths": [ "/health" ],
    ///   "SensitivePaths": [ "/api/v1/users/password" ]
    /// }
    /// </code>
    /// </example>
    public sealed class RkdHttpLoggingOptions
    {
        /// <summary>Turns the capture on or off (e.g. per environment). Defaults to <see langword="true"/>.</summary>
        public bool Enabled { get; set; } = true;

        /// <summary>
        /// Maximum number of entries waiting to be written. When the queue is full (sinks slower than the traffic),
        /// new entries are dropped — requests are never blocked. Defaults to 10,000.
        /// </summary>
        public int QueueCapacity { get; set; } = 10_000;

        /// <summary>Maximum number of entries passed to a sink at once. Defaults to 100.</summary>
        public int BatchSize { get; set; } = 100;

        /// <summary>How long the queued entries may take to be written when the application stops. Defaults to 5 seconds.</summary>
        public TimeSpan ShutdownTimeout { get; set; } = TimeSpan.FromSeconds(5);

        /// <summary>
        /// How long a sink that failed is left alone before it gets entries again, so a destination that is down is not
        /// hit (and waited for) on every batch. Doubles on each consecutive failure, up to <see cref="MaxFailurePause"/>.
        /// While every sink is paused, the entries wait in the queue (up to <see cref="QueueCapacity"/>) and are written
        /// when the destination comes back. <see cref="TimeSpan.Zero"/> turns the pause off. Defaults to 30 seconds.
        /// </summary>
        public TimeSpan FailurePause { get; set; } = TimeSpan.FromSeconds(30);

        /// <summary>Longest pause of a sink that keeps failing (see <see cref="FailurePause"/>). Defaults to 5 minutes.</summary>
        public TimeSpan MaxFailurePause { get; set; } = TimeSpan.FromMinutes(5);

        /// <summary>
        /// Wait before the one new attempt after a transient failure of a sink (a database error marked transient, a
        /// timeout). Defaults to 1 second.
        /// </summary>
        public TimeSpan TransientRetryDelay { get; set; } = TimeSpan.FromSeconds(1);

        /// <summary>Maximum bytes kept of each request and response body. Defaults to 32 KB.</summary>
        public int MaxBodyBytes { get; set; } = 32 * 1024;

        /// <summary>
        /// Captures request bodies (text content types only). Defaults to <see langword="true"/>. When
        /// <see langword="false"/>, the body is never in the log, not even of failed requests: see
        /// <see cref="LogRequestBodyOnSuccess"/> to keep it only for them.
        /// </summary>
        public bool CaptureRequestBody { get; set; } = true;

        /// <summary>
        /// Captures response bodies (text content types only). Defaults to <see langword="true"/>. When
        /// <see langword="false"/>, the body is never in the log, not even of failed requests: see
        /// <see cref="LogResponseBodyOnSuccess"/> to keep it only for them.
        /// </summary>
        public bool CaptureResponseBody { get; set; } = true;

        /// <summary>
        /// Whether requests that succeeded keep their request body in the entry. <see langword="null"/> (the default) or
        /// <see langword="true"/>: yes. <see langword="false"/>: the entry is still written, but only failed requests
        /// (<see cref="KeepBodiesWhen"/>) keep the body, so problems can still be diagnosed.
        /// </summary>
        /// <remarks>
        /// The outcome is known only after the response, so the capture still runs, up to <see cref="MaxBodyBytes"/>, and
        /// is discarded at the end. An endpoint can override this with <see cref="HttpLogBodiesAttribute"/> or
        /// <c>WithHttpLogBodies</c>. Only <see cref="CaptureRequestBody"/> avoids the capture altogether.
        /// </remarks>
        public bool? LogRequestBodyOnSuccess { get; set; }

        /// <summary>
        /// Whether requests that succeeded keep their response body in the entry. <see langword="null"/> (the default) or
        /// <see langword="true"/>: yes. <see langword="false"/>: the entry is still written, but only failed requests
        /// (<see cref="KeepBodiesWhen"/>) keep the body, so problems can still be diagnosed.
        /// </summary>
        /// <remarks>
        /// The outcome is known only after the response, so the capture still runs, up to <see cref="MaxBodyBytes"/>, and
        /// is discarded at the end. An endpoint can override this with <see cref="HttpLogBodiesAttribute"/> or
        /// <c>WithHttpLogBodies</c>. Only <see cref="CaptureResponseBody"/> avoids the capture altogether.
        /// </remarks>
        public bool? LogResponseBodyOnSuccess { get; set; }

        /// <summary>
        /// Decides which requests keep the bodies that <see cref="LogRequestBodyOnSuccess"/> and
        /// <see cref="LogResponseBodyOnSuccess"/> would drop. It receives the entry, still without the bodies, and replaces
        /// the default: status code 400 or above, or an exception.
        /// </summary>
        /// <example>
        /// <code>
        /// o.KeepBodiesWhen = (context, entry) => entry.StatusCode >= 500 || entry.Duration > TimeSpan.FromSeconds(5);
        /// </code>
        /// </example>
        public Func<HttpContext, HttpLogEntry, bool>? KeepBodiesWhen { get; set; }

        /// <summary>Captures request headers. Defaults to <see langword="true"/>.</summary>
        public bool CaptureRequestHeaders { get; set; } = true;

        /// <summary>
        /// Does not log the Scalar UI and the OpenAPI documents. Defaults to <see langword="true"/>.
        /// </summary>
        public bool ExcludeDocumentation { get; set; } = true;

        /// <summary>
        /// Paths that are not logged (by segment: <c>/health</c> also excludes <c>/health/ready</c>, not <c>/healthy</c>).
        /// </summary>
        public ISet<string> ExcludedPaths { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Paths whose request and response bodies are replaced by <c>[REDACTED]</c> (logins, password changes, tokens).
        /// The login endpoint of <c>WithJwtLoginEndpoint</c> is always included.
        /// </summary>
        public ISet<string> SensitivePaths { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Request headers whose values are replaced by <c>[REDACTED]</c>. <c>Authorization</c> keeps only its scheme
        /// (<c>Bearer [REDACTED]</c>). Defaults: <c>Authorization</c>, <c>Proxy-Authorization</c>, <c>Cookie</c>,
        /// <c>X-API-Key</c> (and the header configured in <c>WithApiKeyAuth</c>).
        /// </summary>
        public ISet<string> RedactedHeaders { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Authorization", "Proxy-Authorization", "Cookie", "X-API-Key"
        };

        /// <summary>
        /// Query string parameters whose values are replaced by <c>[REDACTED]</c>. Defaults: <c>access_token</c>,
        /// <c>token</c>, <c>api_key</c>, <c>apikey</c>, <c>password</c>, <c>secret</c>.
        /// </summary>
        public ISet<string> RedactedQueryParameters { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "access_token", "token", "api_key", "apikey", "password", "secret"
        };

        /// <summary>
        /// Claims read, in order, to fill <see cref="HttpLogEntry.UserName"/> — the first one present wins. Replace
        /// them when users are identified by something else (e.g. <c>["cpf"]</c> or <c>["email"]</c>).
        /// Defaults: <c>ClaimTypes.Name</c>, <c>name</c>, <c>preferred_username</c>, <c>unique_name</c>,
        /// <c>ClaimTypes.Email</c>, <c>email</c>.
        /// </summary>
        public string[] UserNameClaimTypes { get; set; } =
        [
            System.Security.Claims.ClaimTypes.Name, "name", "preferred_username", "unique_name",
            System.Security.Claims.ClaimTypes.Email, "email"
        ];

        /// <summary>
        /// Claims read, in order, to fill <see cref="HttpLogEntry.UserId"/>. Defaults: <c>ClaimTypes.NameIdentifier</c>,
        /// <c>sub</c>, <c>oid</c>.
        /// </summary>
        public string[] UserIdClaimTypes { get; set; } =
        [
            System.Security.Claims.ClaimTypes.NameIdentifier, "sub", "oid"
        ];

        /// <summary>Application name written to every entry. Defaults to the host application name.</summary>
        public string? ApplicationName { get; set; }

        /// <summary>
        /// Decides, after the response, whether the request is logged (e.g. only errors:
        /// <c>context =&gt; context.Response.StatusCode &gt;= 400</c>).
        /// </summary>
        public Func<HttpContext, bool>? Filter { get; set; }

        /// <summary>Adds or changes data of the entry before it is queued (e.g. <c>entry.Properties["tenant"] = ...</c>).</summary>
        public Action<HttpContext, HttpLogEntry>? Enrich { get; set; }

        internal void Validate()
        {
            if (QueueCapacity <= 0)
                throw new InvalidOperationException("HttpLogging: 'QueueCapacity' must be greater than zero.");

            if (BatchSize <= 0)
                throw new InvalidOperationException("HttpLogging: 'BatchSize' must be greater than zero.");

            if (MaxBodyBytes < 0)
                throw new InvalidOperationException("HttpLogging: 'MaxBodyBytes' cannot be negative.");

            if (ShutdownTimeout < TimeSpan.Zero)
                throw new InvalidOperationException("HttpLogging: 'ShutdownTimeout' cannot be negative.");

            if (FailurePause < TimeSpan.Zero || MaxFailurePause < TimeSpan.Zero || TransientRetryDelay < TimeSpan.Zero)
                throw new InvalidOperationException(
                    "HttpLogging: 'FailurePause', 'MaxFailurePause' and 'TransientRetryDelay' cannot be negative.");
        }
    }
}
