using System.Diagnostics;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Rkd.Scalar.Infrastructure;
using Rkd.Scalar.Logging;

namespace Rkd.Scalar.HttpLogging
{
    /// <summary>
    /// Outermost middleware of <c>WithHttpLogging()</c>: measures the request, captures what the application reads
    /// and writes (without extra buffering), redacts credentials and queues the entry. Nothing here can fail or
    /// slow down the request: capture errors are ignored and the queue never waits.
    /// </summary>
    internal sealed partial class HttpLoggingMiddleware
    {
        private const string Redacted = "[REDACTED]";

        private const int MaxExceptionLength = 32 * 1024;

        private readonly RequestDelegate _next;

        private readonly RkdHttpLoggingOptions _options;

        private readonly HttpLogQueue _queue;

        private readonly ScalarFeatureRegistry _registry;

        private readonly ILogger<HttpLoggingMiddleware> _logger;

        private readonly string _applicationName;

        private readonly HashSet<string> _redactedHeaders;

        public HttpLoggingMiddleware(
            RequestDelegate next,
            RkdHttpLoggingOptions options,
            HttpLogQueue queue,
            ScalarFeatureRegistry registry,
            IHostEnvironment environment,
            IOptionsMonitor<ApiKeyAuthenticationOptions> apiKeyOptions,
            ILogger<HttpLoggingMiddleware> logger)
        {
            _next = next;
            _options = options;
            _queue = queue;
            _registry = registry;
            _logger = logger;
            _applicationName = options.ApplicationName ?? environment.ApplicationName;
            _redactedHeaders = new HashSet<string>(options.RedactedHeaders, StringComparer.OrdinalIgnoreCase);

            // The header of WithApiKeyAuth carries a credential too, whatever its name.
            if (registry.AuthenticationSchemes.Contains(RkdScalarAuthenticationSchemes.ApiKey) &&
                apiKeyOptions.Get(RkdScalarAuthenticationSchemes.ApiKey).HeaderName is { Length: > 0 } apiKeyHeader)
            {
                _redactedHeaders.Add(apiKeyHeader);
            }
        }

        public async Task InvokeAsync(HttpContext context)
        {
            if (!_options.Enabled || IsExcluded(context.Request.Path))
            {
                await _next(context);
                return;
            }

            var startedAt = DateTimeOffset.UtcNow;
            var timestamp = Stopwatch.GetTimestamp();
            var sensitive = MatchesAny(context.Request.Path, _options.SensitivePaths) ||
                            MatchesAny(context.Request.Path, _registry.SensitivePaths);

            CapturingRequestStream? requestCapture = null;
            Stream? originalRequestBody = null;

            // The endpoint is only known after routing: the captures check its metadata when the body is read or written,
            // so the body of a sensitive endpoint is not even kept in memory.
            if (_options.CaptureRequestBody && !sensitive && IsText(context.Request.ContentType))
            {
                originalRequestBody = context.Request.Body;
                requestCapture = new CapturingRequestStream(originalRequestBody, _options.MaxBodyBytes, () => IsSensitiveEndpoint(context));
                context.Request.Body = requestCapture;
            }

            var originalResponseBody = context.Features.Get<IHttpResponseBodyFeature>();
            CapturingResponseBody? responseCapture = null;

            if (originalResponseBody is not null)
            {
                var captureText = _options.CaptureResponseBody && !sensitive;

                responseCapture = new CapturingResponseBody(
                    originalResponseBody,
                    captureText ? _options.MaxBodyBytes : 0,
                    () => captureText && IsText(context.Response.ContentType) && !IsSensitiveEndpoint(context));

                context.Features.Set<IHttpResponseBodyFeature>(responseCapture);
            }

            Exception? unhandled = null;

            try
            {
                await _next(context);
            }
            catch (Exception exception)
            {
                unhandled = exception;
                throw;
            }
            finally
            {
                if (responseCapture is not null)
                {
                    try
                    {
                        await responseCapture.FlushWriterAsync();
                    }
                    finally
                    {
                        context.Features.Set(originalResponseBody);
                    }
                }

                if (originalRequestBody is not null)
                    context.Request.Body = originalRequestBody;

                try
                {
                    var entry = CreateEntry(context, startedAt, timestamp, sensitive, requestCapture, responseCapture, unhandled);

                    if (entry is not null)
                        _queue.Enqueue(entry);
                }
                catch (Exception exception)
                {
                    LogCaptureFailed(_logger, exception, context.Request.Path);
                }
                finally
                {
                    // What did not go into the entry goes back to the pool.
                    requestCapture?.Capture.Release();
                    responseCapture?.Capture.Release();
                }
            }
        }

        private HttpLogEntry? CreateEntry(
            HttpContext context,
            DateTimeOffset startedAt,
            long timestamp,
            bool sensitive,
            CapturingRequestStream? requestCapture,
            CapturingResponseBody? responseCapture,
            Exception? unhandled)
        {
            var request = context.Request;
            var response = context.Response;

            // An exception that escapes the pipeline becomes a 500 for the client.
            var statusCode = unhandled is not null && !response.HasStarted ? StatusCodes.Status500InternalServerError : response.StatusCode;

            if (_options.Filter is not null && !_options.Filter(context))
                return null;

            // Also when something read the body before routing: the bodies stay out of the entry.
            sensitive |= IsSensitiveEndpoint(context);

            var exception = unhandled ?? HttpLogItems.GetException(context);
            var connection = context.Connection;

            var entry = new HttpLogEntry
            {
                TraceId = Activity.Current?.Id ?? context.TraceIdentifier,
                StartedAt = startedAt,
                Duration = Stopwatch.GetElapsedTime(timestamp),
                ApplicationName = _applicationName,
                Method = request.Method,
                Scheme = request.Scheme,
                Host = request.Host.HasValue ? request.Host.Value : null,
                PathBase = request.PathBase.HasValue ? request.PathBase.Value : null,
                Path = request.Path.Value ?? string.Empty,
                QueryString = request.QueryString.HasValue ? RedactQuery(request.Query, request.QueryString.Value!) : null,
                RoutePattern = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText,
                Protocol = request.Protocol,
                StatusCode = statusCode,
                IsSuccess = statusCode < 400,
                ErrorCode = HttpLogItems.GetErrorCode(context),
                // The message of an exception may carry a connection string or a token, as in the application log.
                Exception = exception is null ? null : LogText.Cut(LogText.Redact(LogText.ToText(exception), Redacted), MaxExceptionLength),
                UserName = FindClaim(context.User, _options.UserNameClaimTypes),
                UserId = FindClaim(context.User, _options.UserIdClaimTypes),
                ClientIp = connection.RemoteIpAddress?.ToString(),
                ClientPort = connection.RemotePort == 0 ? null : connection.RemotePort,
                LocalIp = connection.LocalIpAddress?.ToString(),
                LocalPort = connection.LocalPort == 0 ? null : connection.LocalPort,
                ConnectionId = connection.Id,
                UserAgent = request.Headers.UserAgent.ToString() is { Length: > 0 } agent ? agent : null,
                Referer = request.Headers.Referer.ToString() is { Length: > 0 } referer ? RedactHeader("Referer", referer) : null,
                Locale = request.Headers.AcceptLanguage.ToString() is { Length: > 0 } locale ? locale : null,
                RequestContentType = request.ContentType,
                RequestContentLength = request.ContentLength,
                ResponseContentType = response.ContentType,
                ResponseSize = responseCapture?.Size
            };

            if (_options.CaptureRequestHeaders)
            {
                foreach (var (name, value) in request.Headers)
                    entry.RequestHeaders[name] = RedactHeader(name, value.ToString());
            }

            // Only now the outcome is known: the entry goes to the decision still without the bodies.
            var bodies = context.GetEndpoint()?.Metadata.GetMetadata<IHttpLogBodiesMetadata>();
            var requestOnSuccess = bodies?.LogRequestBodyOnSuccess ?? _options.LogRequestBodyOnSuccess ?? true;
            var responseOnSuccess = bodies?.LogResponseBodyOnSuccess ?? _options.LogResponseBodyOnSuccess ?? true;
            var keepOnFailure = (!requestOnSuccess || !responseOnSuccess) && KeepBodies(context, entry);
            var keepRequest = requestOnSuccess || keepOnFailure;
            var keepResponse = responseOnSuccess || keepOnFailure;

            if (sensitive)
            {
                entry.RequestBody = keepRequest && _options.CaptureRequestBody && IsText(request.ContentType) ? Redacted : null;
                entry.ResponseBody = keepResponse && _options.CaptureResponseBody && IsText(response.ContentType) ? Redacted : null;
            }
            else
            {
                if (keepRequest && requestCapture is not null)
                {
                    entry.RequestBody = requestCapture.Capture.GetTextAndRelease();
                    entry.RequestBodyTruncated = requestCapture.Capture.Truncated;
                }

                if (keepResponse && responseCapture is { Captured: true })
                {
                    entry.ResponseBody = responseCapture.Capture.GetTextAndRelease();
                    entry.ResponseBodyTruncated = responseCapture.Capture.Truncated;
                }
            }

            _options.Enrich?.Invoke(context, entry);

            return entry;
        }

        private bool KeepBodies(HttpContext context, HttpLogEntry entry) =>
            _options.KeepBodiesWhen is { } keepBodiesWhen
                ? keepBodiesWhen(context, entry)
                : !entry.IsSuccess || entry.Exception is not null;

        private bool IsExcluded(PathString path)
        {
            if (MatchesAny(path, _options.ExcludedPaths))
                return true;

            if (!_options.ExcludeDocumentation)
                return false;

            var options = _registry.Options;
            var openApiPrefix = options.OpenApiRoutePattern.Split('{')[0].TrimEnd('/');

            return path.StartsWithSegments(options.ScalarRoutePrefix, StringComparison.OrdinalIgnoreCase) ||
                   (openApiPrefix.Length > 0 && path.StartsWithSegments(openApiPrefix, StringComparison.OrdinalIgnoreCase));
        }

        private static bool MatchesAny(PathString path, IEnumerable<string> prefixes)
        {
            foreach (var prefix in prefixes)
            {
                if (!string.IsNullOrWhiteSpace(prefix) &&
                    path.StartsWithSegments("/" + prefix.Trim().Trim('/'), StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsSensitiveEndpoint(HttpContext context) =>
            context.GetEndpoint()?.Metadata.GetMetadata<ISensitiveHttpLogMetadata>() is not null;

        private string RedactHeader(string name, string value)
        {
            if (!_redactedHeaders.Contains(name))
            {
                // The page the request came from: its query string may carry a token, like the one of the request.
                return name.Equals("Referer", StringComparison.OrdinalIgnoreCase) ? RedactUrl(value) : value;
            }

            // Authorization keeps its scheme ("Bearer [REDACTED]"), useful to tell the authentication used.
            if (name.Equals("Authorization", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Proxy-Authorization", StringComparison.OrdinalIgnoreCase))
            {
                var space = value.IndexOf(' ');
                return space > 0 ? $"{value[..space]} {Redacted}" : Redacted;
            }

            return Redacted;
        }

        /// <summary>
        /// <paramref name="url"/> with the values of <see cref="RkdHttpLoggingOptions.RedactedQueryParameters"/> redacted
        /// and without its fragment, which browsers never send.
        /// </summary>
        internal string RedactUrl(string url)
        {
            var hash = url.IndexOf('#');

            if (hash >= 0)
                url = url[..hash];

            var question = url.IndexOf('?');

            if (question < 0 || question == url.Length - 1)
                return url;

            var query = url[question..];

            return string.Concat(url.AsSpan(0, question), RedactQuery(QueryHelpers.ParseQuery(query), query));
        }

        /// <summary><paramref name="original"/> (with its <c>?</c>), rebuilt only when it has a parameter to redact.</summary>
        private string RedactQuery(IEnumerable<KeyValuePair<string, StringValues>> query, string original)
        {
            if (!query.Any(parameter => _options.RedactedQueryParameters.Contains(parameter.Key)))
                return original;

            var builder = new StringBuilder("?");

            foreach (var (key, values) in query)
            {
                var redact = _options.RedactedQueryParameters.Contains(key);

                foreach (var value in values.Count == 0 ? [string.Empty] : values.ToArray())
                {
                    if (builder.Length > 1)
                        builder.Append('&');

                    builder.Append(Uri.EscapeDataString(key)).Append('=')
                        .Append(redact ? Redacted : Uri.EscapeDataString(value ?? string.Empty));
                }
            }

            return builder.ToString();
        }

        private static string? FindClaim(ClaimsPrincipal? user, string[]? claimTypes)
        {
            if (user?.Identity?.IsAuthenticated != true || claimTypes is null)
                return null;

            foreach (var type in claimTypes)
            {
                if (!string.IsNullOrWhiteSpace(type) && user.FindFirst(type)?.Value is { Length: > 0 } value)
                    return value;
            }

            return null;
        }

        /// <summary>Text content types: JSON, XML, text/*, forms and JavaScript. Multipart (files) and binaries are not captured.</summary>
        internal static bool IsText(string? contentType)
        {
            if (string.IsNullOrEmpty(contentType))
                return false;

            var mediaType = contentType.Split(';')[0].Trim();

            return mediaType.StartsWith("text/", StringComparison.OrdinalIgnoreCase) ||
                   mediaType.EndsWith("json", StringComparison.OrdinalIgnoreCase) ||
                   mediaType.EndsWith("xml", StringComparison.OrdinalIgnoreCase) ||
                   mediaType.Equals("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase) ||
                   mediaType.Equals("application/javascript", StringComparison.OrdinalIgnoreCase) ||
                   mediaType.Equals("application/graphql", StringComparison.OrdinalIgnoreCase);
        }

        [LoggerMessage(EventId = 34, Level = LogLevel.Debug, Message = "The HTTP log entry of {Path} could not be created.")]
        private static partial void LogCaptureFailed(ILogger logger, Exception exception, PathString path);
    }
}
