# Changelog

All notable changes to this project are documented here.
The project follows [Semantic Versioning](https://semver.org/): public APIs are never
removed or changed in a breaking way within a major version (enforced by package validation).

## 2.16.0

### Added

- **Audiences per token: `CreateTokenAsync(identity, new JwtTokenSettings { Audiences = ["my-admin"] })`.**
  - Until now every issued token carried `Audience` and all `AdditionalAudiences`, so a token meant for one API (or
    for one kind of client) was also accepted by all the others. Now each token can carry only the audience it is for.
  - `JwtTokenSettings` also takes `Lifetime` or `ExpiresAt`, and `AdditionalClaims`. What is left out uses the
    configured value.
  - An empty list or a blank audience is refused: a token without `aud` is never issued.
  - The audiences accepted when validating do not change: `Audience` and `AdditionalAudiences`.
- **`RkdJwtTokenOptions.Audiences`** does the same for the service tokens of `AddRkdJwtToken`, per HTTP client.

### Changed

- Public API only added; tokens issued by the existing calls are the same. A custom `IJwtTokenService` keeps compiling
  and working: it only needs to override the new method to support audiences per token (until then, asking for them
  throws `NotSupportedException`). Package validation compares every package with 2.15.1.

## 2.15.1

### Security

- **`Microsoft.Bcl.Cryptography` 10.0.2 → 10.0.16: [CVE-2026-128145](https://github.com/advisories/GHSA-jhxf-6qff-p2jg)
  (denial of service, high).** It comes from `Microsoft.IdentityModel.Tokens`, and the latest version (8.25.0) still
  asks for the vulnerable one. `Rkd.Scalar.Abstractions` now references the fixed version directly, so every package
  except `Rkd.Scalar.Errors` (which never had it) gets it. The `NU1903` restore warning is gone.
- `Microsoft.AspNetCore.Authentication.JwtBearer`, `Microsoft.AspNetCore.OpenApi`,
  `Microsoft.Extensions.Configuration.Binder` and `System.Security.Cryptography.Pkcs` 10.0.15 → 10.0.16, the .NET
  release with the same fix. Update the .NET runtime or Hosting Bundle of the servers to 10.0.16 too: the shared
  framework is not updated by a package.

### Changed

- `Microsoft.IdentityModel.Tokens` 8.19.2 → 8.25.0; `Microsoft.Extensions.Logging.Abstractions` 8.0.0 → 8.0.3.
- No change in the public API. Package validation compares every package with 2.15.0.

## 2.15.0

### Fixed

- **The HTTP log and the application log now count the entries dropped when their queue is full.**
  - Both queues drop new entries when full (`BoundedChannelFullMode.DropWrite`). In that mode `TryWrite` also
    answers `true` when it drops the entry, so the count stayed at zero.
  - The warnings "… entries were dropped because the queue was full" (event ids 32 and 62) were therefore never
    logged, exactly when the sinks could not keep up. Now every dropped entry is counted.
- **The exception in the HTTP log is redacted like in the application log.** It was stored as it was: a
  connection string (`Password=…`), a `client_secret` or a `Bearer …` credential in its message reached the log
  table. The same redaction as the application log now applies, with `[REDACTED]` as the marker.
- **The `Referer` of the HTTP log is redacted.**
  - The page the request came from may carry a token in its query string (`?access_token=…`).
  - The `RedactedQueryParameters` of the request now also apply to the `Referer` (column and request header), and
    its fragment is dropped (browsers never send it).
  - A `Referer` in `RedactedHeaders` is still fully redacted.

### Added

- **The JWT signing key resolver is protected from tokens with random `kid` values.** The `kid` comes from a
  token not validated yet. Before, the cache of unknown `kid`s only stopped the same `kid` from being looked up
  again, so every new `kid` became one more concurrent query to the key store.
  - `JwtSigningKeyResolverOptions.MaxConcurrentLookups` (4): lookups running at the same time, whatever the `kid`. A
    lookup waits up to 2 s for a free slot. After that, the token is rejected (401) without calling the resolver.
    Cached keys never wait.
  - After a failure of the resolver, the lookups pause for 5 s. Before, a key store that was down was called (and
    logged an error) on every request.
  - A token the validation rejects anyway (issuer out of `ValidIssuer`/`ValidIssuers`, algorithm out of
    `ValidAlgorithms`, expired beyond the clock skew) no longer reaches the resolver. With your own validators or
    issuers from an `Authority`'s configuration, these checks are left to the validation.
  - A token rejected by these protections is not remembered: a valid `kid` works on the next request.
  - New warnings (event ids 22 and 23, at most one every 30 s) say when tokens are rejected for these reasons.
    Event id 20 also says how long the lookups pause.

### Changed

- **Bodies of sensitive endpoints are not even kept in memory.** A `[SensitiveHttpLog]` / `WithSensitiveHttpLog()`
  endpoint is known only after routing. Its bodies were captured and then discarded. Now the capture checks the
  endpoint when the body is read or written, and keeps nothing. What was captured before routing is still
  discarded.
- Captured bodies are cleared before their buffer goes back to the `ArrayPool`.
- Public API only added (`JwtSigningKeyResolverOptions.MaxConcurrentLookups`). Package validation compares every
  package with 2.14.0.

## 2.14.0

### Added

- **Application logs in the database: `WithAppLogging()`.**
  - A logging provider (alias `RkdDatabase`) writes the `ILogger` logs, `Warning` and above by default
    (`AppLogging:MinimumLevel`), to the `IAppLogSink`s, through a bounded queue and a background writer, like the HTTP
    log. The request is never slowed down or broken.
  - Each `AppLogEntry` has the `traceId` of the request that was running: the same of the problem details response
    and of the HTTP log row. It also has the method, path and user of that request; the exception with its stack trace
    and its type; the template and its values; the logging scopes; the application, environment, machine and process;
    and a `Fingerprint`, the same for every occurrence of the same problem.
  - Values of credentials in the message, the template, the exception and the properties are redacted (`Password=`,
    `client_secret`, `api_key`, `Bearer`/`Basic` credentials…). Texts are cut at `MaxMessageLength` and
    `MaxExceptionLength`.
  - `MaxEntriesPerMinute` (600) keeps an error in a loop from flooding the database. One warning counts what was left
    out; critical logs are always written.
  - The logs of the writer and of the sinks never reach the sinks, so a database that is down does not feed the queue
    with its own failures.
  - While running, it also logs the exceptions of tasks nobody observed. The unhandled exception that terminates the
    process is written at once.
  - `RkdAppLogging.WriteFatal(exception, message)` writes a critical entry, and what is still queued, straight to the
    sinks. Use it around `app.Run()`, so a failure at startup is in the log too.
  - Destinations: `WriteAppLogsToPostgres()` (section `AppLogging:Postgres`) and `WriteAppLogsToSqlServer()`
    (`AppLogging:SqlServer`), in the existing packages, or your own `IAppLogSink` (`WithAppLogSink`).
    `PostgresAppLogTable` and `SqlServerAppLogTable` create the table, indexed by time, trace id and fingerprint.
  - `AppLogEntry` and `IAppLogSink` are in `Rkd.Scalar.Abstractions`, which now references
    `Microsoft.Extensions.Logging.Abstractions` (for `LogLevel`; it was already a transitive dependency).
- **Retention: old log rows deleted on a schedule.**
  - Each destination has a `Retention` section (`HttpLogging:Postgres:Retention`, `AppLogging:SqlServer:Retention`…),
    off unless `Days` is set.
  - Rows older than `Days` are deleted every `Interval` (1 h), in batches of `BatchSize` (5,000), for at most
    `MaxDuration` (1 min) per run. While a backlog remains, the next run comes after 1 minute. The first run comes
    1 to 10 minutes after the start.
  - With several instances, only the one that holds the database lock purges: a PostgreSQL advisory lock or a SQL Server
    `sp_getapplock`, on a connection that is not pooled.
  - The database clock decides what is old.
  - `Retention:ConnectionString` / `ConnectionStringName` lets an account allowed to delete do the purge, so the
    account that writes only needs `INSERT`.
  - Failures are logged and retried at the next interval; they never stop the application.
  - `ILogRetentionTask` and `WithLogRetention(factory)` purge a sink of your own.
- **A failing log sink is paused.**
  - Before, the HTTP log called a failing sink on every batch: with a database that is down, the writer waited for the
    connection timeout batch after batch. Every batch was discarded.
  - Now the sink is paused for `FailurePause` (30 s), doubling on each consecutive failure up to `MaxFailurePause`
    (5 min). While every sink is paused, the entries wait in the bounded queue and are written when the destination
    comes back.
  - A transient failure (`DbException.IsTransient`, a timeout) is retried once after `TransientRetryDelay` (1 s).
  - The recovery message says how many entries the sink missed while paused.

### Fixed

- **`WriteHttpLogsToPostgres` and `WriteHttpLogsToSqlServer` no longer require a connection string when the HTTP log
  is off.**
  - They threw at startup without a connection string even with `"HttpLogging": { "Enabled": false }`. An environment
    without the logs database could not simply turn the log off.
  - Now, with the log off, no sink is registered and the application starts.
  - With the log on, a missing connection string still fails at startup, and the message now mentions the switch.
- **The log table is no longer lost when two instances create it at the same time.** With `CreateTable`, an instance
  that failed to create the table (or its schema) because another one had just created it discarded the batch and
  paused. Now it uses the table that exists.

### Changed

- Public API only added (package validation compares every package with 2.13.1). The internals of the PostgreSQL and
  SQL Server sinks are shared by the HTTP log and the application log. Their tables, columns and behavior are
  unchanged.
- The messages of the sinks (event ids 40, 41, 50 and 51) name the log ("HTTP log table … created.").
- The warning of a failing HTTP log sink (event id 30) also says how long the sink pauses.

## 2.13.1

### Fixed

- **`WithJsonNaming` no longer rejects form and query string models with an empty `errors`.**
  - `WithJsonNaming` names validation errors with the JSON names (`unit_price`). The form and query string binders
    still write one model state entry per property under the C# name (`UnitPrice`), and validation never reached it.
  - Each such entry stayed "unvalidated", `ModelState.IsValid` was false and `[ApiController]` answered
    400 `VALIDATION_ERROR` with `"errors": {}` to every request. It happened as soon as a `[FromForm]` or
    `[FromQuery]` complex model had a property whose JSON name differs from its C# name (`ReviewWithAi`), typically a
    form with `IFormFile` uploads. Nothing in the answer or in the log said which field.
  - Properties with an explicit name (`[FromQuery(Name = "page_size")]`) and `[FromBody]` models were never affected.
  - Now these left-over entries are marked valid before the `[ApiController]` check. Validation itself already ran
    under the JSON name: its errors (`[Range]`, `[Required]`…) are answered as before, keyed by the JSON name, and so
    are binding errors (`"abc"` for a number).

## 2.13.0

### Fixed

- **The only Rkd.Scalar scheme is the default scheme, also next to schemes of the application.**
  - `WithBearerAuth`, `WithBasicAuth` and `WithApiKeyAuth` did not set a default scheme. A plain `[Authorize]` only
    worked because ASP.NET Core adopts the only registered scheme as the default by itself.
  - As soon as the application registered a scheme of its own (e.g. `AddAuthentication().AddScheme(...)` for a policy
    that names it), there was no default any more. Every plain `[Authorize]` then answered 500 ("No
    authenticationScheme was specified, and there was no DefaultChallengeScheme found"), even with a valid token, and
    nothing said so at startup.
  - Now, when the application sets no default (`DefaultScheme`, `DefaultAuthenticateScheme`, `DefaultChallengeScheme`
    all unset) and exactly one Rkd.Scalar scheme is enabled, that scheme becomes `DefaultScheme`.
  - A default chosen by the application, or by `WithDefaultAuthenticationScheme`, is never touched.
  - Applications with one Rkd.Scalar scheme and nothing else behave as before.
- **No more AV0014 on `[ApiModule]` controllers.** The analyzer of Asp.Versioning ("Add [ApiController] to the
  controller or assembly") compares the attribute by its exact name. Every `[ApiModule]` controller got the warning,
  although `[ApiModule]` derives from `[ApiController]` and ASP.NET Core and API versioning treat it as one.
  - The package now ships a diagnostic suppressor (`RKDSCALAR0001`, in `analyzers/dotnet/cs`). It suppresses AV0014
    where an attribute implementing `IApiBehaviorMetadata` is on the controller, on a base class or on the assembly,
    which is the same rule as at run time.
  - The warning stays on controllers without the API behavior.

### Added

- **Endpoints that need a missing default scheme are reported at startup.** This covers a policy that names no scheme
  (a plain `[Authorize]`, `RequireAuthorization()`, the fallback policy) when there is no default challenge scheme,
  typically two Rkd.Scalar schemes without `WithDefaultAuthenticationScheme`.
  - Rkd.Scalar logs one warning (category `Rkd.Scalar.Authentication`). It names those endpoints, the registered
    schemes and the fix: `WithDefaultAuthenticationScheme()`, `AddAuthentication("scheme")`, or naming the schemes in
    the policy.
  - It never stops the startup: the other endpoints of those applications work and keep working.

### Changed

- No public API added, changed or removed. All packages published as 2.13.0. Package validation compares every package
  with 2.12.1.

## 2.12.1

### Changed

- **The namespace is explicit in the documentation**: every type of every package (`RkdError`, `ProblemException`,
  `IProblemLogDetails`, the contracts of Rkd.Scalar.Abstractions) is in `Rkd.Scalar`, which the samples now import.
  The READMEs and the descriptions of Rkd.Scalar.Errors and Rkd.Scalar.Abstractions say so, and that `Rkd.Problems`
  (the client side: `HttpProblemException`) has no `ProblemException`: `using Rkd.Problems;` instead of
  `using Rkd.Scalar;` ends in CS0246 ("ProblemException could not be found"), also in tests. No code change.
- Dependencies: ASP.NET Core / Extensions 10.0.15, Scalar.AspNetCore 2.21.0, Microsoft.OpenApi 2.13.1,
  Microsoft.Data.SqlClient 7.1.2, System.Security.Cryptography.Pkcs 10.0.15, Npgsql 10.0.4. Tests:
  Microsoft.NET.Test.Sdk 18.12.0, xunit.v3 4.0.3, coverlet.collector 10.1.1.
- `Microsoft.IdentityModel.Tokens` stays on 8.19.2, the version Microsoft.AspNetCore.Authentication.JwtBearer 10.0.15
  uses for the other `Microsoft.IdentityModel.*` packages: mixing versions of that family fails at run time.
- Not updated, new major versions: ASP.NET Core 11 (needs `net11.0`), Microsoft.OpenApi 3 (Microsoft.AspNetCore.OpenApi
  10 requires 2.x), Scalar.AspNetCore 3, Npgsql 11, Microsoft.Data.SqlClient 8.
- All packages published as 2.12.1. Package validation compares every package with 2.12.0.

## 2.12.0

### Added

- **Invalid routes stop the startup, explained**: an attribute route whose combined template is invalid (typically an
  action parameter `{version}` under the `api/v{version:apiVersion}` prefix of `[ApiModule]`, which repeats the
  parameter name) now stops the application at startup with an `InvalidOperationException` that names the action, the
  template and the fix (e.g. rename it to `{packageVersion}`). ASP.NET Core rejects such a template inside
  `MapControllers`, while building the pipeline or only on the first request (the application starts and every endpoint
  answers 500), and on IIS a startup failure also becomes a 500 on every request, always without naming the action. The
  check runs whatever `RkdScalar:Enabled` says and only parses what ASP.NET Core would parse anyway: applications whose
  routes are valid are not affected.
- `RkdScalarBuilder.WithRouteValidation(bool enabled = true)`: `false` turns the check off and keeps ASP.NET Core's own
  exceptions.

### Fixed

- **`[ApiModule]` parameters bound from the wrong place outside the default versioned route.** ASP.NET Core infers
  whether a simple parameter of an API controller comes from the route or from the query string by reading the routes
  while it builds the controllers, and until now it saw the default versioned template there
  (`api/v{version:apiVersion}/[module]/[controller]`): the effective one (the template without version, when
  `WithVersioning` is not used, or the global template of `WithApiModules`) was only applied at the end. So, without
  `WithVersioning`, an action route `{version}` stopped the startup ("The route parameter name 'version' appears more
  than one time") and a `version` parameter was taken from the route, where it does not exist (always empty), instead of
  the query string; and a parameter of the global template (e.g. `{tenant}` in `"api/{tenant}/[module]/[controller]"`)
  was taken from the query string instead of the route. The effective template is now applied as soon as the controllers
  are created, so these parameters come from where the final route says, also in the OpenAPI document. Applications with
  `WithVersioning` and the default template, and controllers with their own `RouteTemplate`, are not affected; parameters
  with `[FromRoute]`/`[FromQuery]` neither.
- **Endpoints under the paths of the documentation were never reported.** The check of endpoints under `/scalar` and
  `/openapi` ran inside `UseRkdScalar`, before the endpoints of a `WebApplication` are registered, so it never saw any
  (and it compared the display name, which for controllers does not contain the route). It now runs when the pipeline
  is built, compares the route of each endpoint with the paths the documentation actually uses (`ScalarRoutePrefix` and
  the fixed start of `OpenApiRoutePattern`) segment by segment (`/scalars` is not under `/scalar`), ignores the
  documentation's own endpoints and logs a warning naming the endpoint. It does not stop the application: those
  endpoints have always worked.

### Changed

- All packages published as 2.12.0. Package validation compares every package with 2.11.0.

## 2.11.0

### Added

- **Validity per token**: `IJwtTokenService.CreateTokenAsync(identity, DateTimeOffset expiresAt, ...)` and
  `CreateTokenAsync(identity, TimeSpan lifetime, ...)` issue a token that expires when asked, instead of
  `ExpirationInMinutes`, with every way of signing. Calls without a validity are not affected. They are default
  interface methods: a custom `IJwtTokenService` keeps compiling and working, and throws `NotSupportedException` on
  these calls until it overrides the method with the instant.
- `RkdJwtTokenOptions.Lifetime`: validity of the service tokens of `AddRkdJwtToken`, per client.
- **HTTP log, bodies only of failed requests**: `RkdHttpLoggingOptions.LogRequestBodyOnSuccess` and
  `LogResponseBodyOnSuccess` (`bool?`). `null` (the default) or `true`: as before. `false`: the entry of a request that
  succeeded is written without that body, and failed requests keep it.
- `RkdHttpLoggingOptions.KeepBodiesWhen`: replaces what counts as a failure for those options (default: status code 400
  or above, or an exception).
- `[HttpLogBodies]`, `.WithHttpLogBodies(...)` and `IHttpLogBodiesMetadata`: the same choice per controller, action,
  minimal API endpoint or group, overriding the options in both directions.

### Fixed

- A JSON `null` in `Enabled`, `CaptureRequestBody`, `CaptureResponseBody`, `CaptureRequestHeaders` or
  `ExcludeDocumentation` of the `HttpLogging` section turned the option off, because the configuration binder of .NET 10
  writes `false` to a plain `bool`. It now keeps the default, like leaving the key out.
- Captured bodies that did not go into an entry (dropped by `Filter`, or discarded on sensitive endpoints) go back to
  the buffer pool.

### Changed

- All packages published as 2.11.0. Package validation compares every package with 2.10.0, including
  Rkd.Scalar.Abstractions and Rkd.Scalar.Errors, which had no baseline in their first release.

## 2.10.0

### Added

- New package **Rkd.Scalar.Abstractions**: the contracts implemented outside the API project, without ASP.NET Core —
  `ICredentialValidator<TCredentials>`, `CredentialValidationResult`, `BasicAuthCredentials`, `ApiKeyCredentials`,
  `RkdScalarAuthenticationSchemes`, `IJwtTokenService`, `JwtToken`, `JwtLoginResponse`, `IJwtSigner`,
  `IJwtSigningKeyResolver`, `JwtSigningKey`, `JwtSigningKeyContext`, `RkdPem`, `IHttpLogSink` and `HttpLogEntry`.
  Only dependency: `Microsoft.IdentityModel.Tokens`. An Infrastructure project implements a validator, a signer, a key
  resolver or an HTTP log sink without referencing the whole Rkd.Scalar.
- New package **Rkd.Scalar.Errors**: `RkdError`, `ProblemException` and `IProblemLogDetails`, to throw problems from
  the Domain or Application layers. Depends on Rkd.Problems and the ASP.NET Core shared framework only.
- README: "Layered solutions (Clean Architecture / DDD)" — which package goes in each project.
- `JwtSigningKeyContext` has a public constructor, to unit test an `IJwtSigningKeyResolver`.

### Changed

- Rkd.Scalar depends on both packages, and the types above moved there with the same name and namespace
  (`Rkd.Scalar`). They are forwarded from `Rkd.Scalar.dll`: no code change, and libraries compiled against 2.9 or
  earlier keep working (checked by package validation against 2.9.1).
- `JwtOptions.PrivateKeyPem` / `PublicKeyPem` are imported by `RkdPem`, the same implementation as before; the
  "does not contain a valid PEM" error now carries the import failure as inner exception.
- All packages published as 2.10.0.

## 2.9.1

### Security

- **Rkd.Scalar.HttpLogging.SqlServer** references System.Security.Cryptography.Pkcs 10.0.13: Microsoft.Data.SqlClient
  7.1.1 (still the latest) brings 9.0.18, affected by CVE-2026-84008 (high,
  [GHSA-846f-f764-76mx](https://github.com/advisories/GHSA-846f-f764-76mx)) and CVE-2026-70162 (moderate,
  [GHSA-2fmv-rv2c-59x7](https://github.com/advisories/GHSA-2fmv-rv2c-59x7)), both .NET denial of service.

### Changed

- All packages published as 2.9.1 (Rkd.Scalar, Rkd.Scalar.FluentValidation, Rkd.Scalar.HttpLogging.SqlServer and
  Rkd.Scalar.HttpLogging.Postgres), so the updated dependencies reach nuget.org. No public API change.
- Dependencies updated: ASP.NET Core / Extensions 10.0.13, Scalar.AspNetCore 2.18.2, Microsoft.OpenApi 2.13.0
  (3.x is still incompatible with Microsoft.AspNetCore.OpenApi 10.x), FluentValidation 12.2.0 and Npgsql 10.0.3.

## 2.9.0

### Added

- New package **Rkd.Scalar.HttpLogging.Postgres**: `WriteHttpLogsToPostgres(...)` writes the HTTP logs to PostgreSQL in
  batches with binary `COPY` (Npgsql), from the background writer. Optional table creation
  (`PostgresHttpLogTable.CreateScript(...)`), `snake_case` columns with `jsonb` headers and properties, only the
  columns the table has are written. Configurable from the `HttpLogging:Postgres` section.

## 2.8.1

### Changed

- Dependencies updated: Asp.Versioning 10.2.x, Scalar.AspNetCore 2.17.12, ASP.NET Core / Extensions 10.0.12 and
  Microsoft.OpenApi 2.12.2 (3.x is incompatible with Microsoft.AspNetCore.OpenApi 10.x). No public API change.
- README: "Reading errors in clients (Rkd.Problems)" — how Blazor, WPF, console/MCP and other backends read the
  errors with Rkd.Problems.

## 2.8.0

### Fixed

- The OpenAPI documents and the Scalar UI allow anonymous access: with a `FallbackPolicy` requiring authenticated
  users, `/scalar` and `/openapi/{documentName}.json` answered 401. Access stays governed by `RkdScalar:Enabled` and
  `WithUiProtection`.

### Added

- `RkdPem.ImportPrivateKey` / `ImportECDsaPrivateKey` / `ImportRsaPrivateKey`: the IIS-safe PEM import of 2.7.0 for
  keys managed outside `IJwtTokenService`.
- New package **Rkd.Scalar.FluentValidation**: `WithFluentValidation(assemblies)` registers the validators and
  validates every controller action argument; `.WithFluentValidation()` on minimal API endpoints and groups. Invalid
  requests answer with the Rkd.Scalar validation problem, field names following the JSON naming policy.

## 2.7.0

### Added

- `JwtOptions.AdditionalAudiences` (bindable from the `Jwt` section): issued tokens carry
  `"aud": [Audience, ...AdditionalAudiences]` and validation accepts all of them.
- `RkdJwtTokenOptions.ForwardIncomingToken`: `AddRkdJwtToken` forwards the `Authorization: Bearer` of the current
  request (the logged user's token) and issues a service token only when there is no request or no Bearer token.
- `RkdProblemDetailsOptions.MapUpstreamProblems()`: an `HttpProblemException` (Rkd.Problems) becomes the same 4xx
  (status, `code`, `title`, `detail`, `errors`) or a `502` for 5xx; the other API's status, code and `traceId` go to
  the log.
- Rkd.Scalar references **Rkd.Problems**: the members (`code`, `traceId`, `errors`), `VALIDATION_ERROR`, the default
  codes and the media type come from its shared constants (identical values).

### Fixed

- PEM private keys (`PrivateKeyPem` / `PrivateKeyPath`: PKCS#8, PKCS#1 and SEC1 on P-256/P-384/P-521) are decoded in
  managed code and imported with `ImportParameters`, so they load on IIS application pools without
  "Load User Profile", where `ImportFromPem` failed with `CryptographicException: The system cannot find the file
  specified`. Other formats keep using `ImportFromPem`.

## 2.6.0

### Added

- `[SensitiveHttpLog]` (controllers and actions), `.WithSensitiveHttpLog()` (minimal API endpoints and groups) and
  `ISensitiveHttpLogMetadata`: the HTTP log keeps the entry without its request and response bodies, for routes a
  `SensitivePaths` prefix cannot describe (e.g. `POST api/v1/systems/{id}/keys`).
- `RkdProblemDetailsOptions.UnexpectedError(code, detail, title)`: custom `code`, `detail` and `title` of the `500`
  written for unexpected exceptions, without `Map<Exception>`; the exception is still logged as `Error` and
  `IncludeExceptionDetails` still adds its details in Development.

## 2.5.1

### Fixed

- With `WithJsonNaming` (snake_case, kebab-case…) and `WithProblemDetails()`, problem details written by ASP.NET
  Core's default writer — unknown routes (404), 405, `Results.Problem`, `RkdResults` and exceptions in minimal
  APIs — carried the trace id twice (`trace_id` and `traceId`). The member is now always `traceId`, as documented.

## 2.5.0

### Added

- **HTTP logging** with `WithHttpLogging(options)`: every request captured by the outermost middleware (status,
  duration, route pattern, user, headers, request/response bodies, problem `code`, unhandled exception, trace id),
  queued in a bounded in-memory queue (never blocks, drops when full) and written in batches by a background service
  to the registered `IHttpLogSink`s (`WithHttpLogSink<T>()`), isolated from each other; queued entries are written on
  shutdown. Bodies are captured as they are read/written (no extra buffering, streaming preserved, text only, up to
  `MaxBodyBytes`); credentials are redacted (Authorization scheme kept, cookies, API key header, token query
  parameters); sensitive paths and the login endpoint never store bodies; Scalar/OpenAPI routes are excluded.
  Configurable user claims (`UserNameClaimTypes`, `UserIdClaimTypes`), `Filter`, `Enrich` and the `HttpLogging`
  configuration section.
- New package **Rkd.Scalar.HttpLogging.SqlServer**: `WriteHttpLogsToSqlServer(...)` writes each batch with
  `SqlBulkCopy`, optionally creates the schema/table (`CreateTable`, or `SqlServerHttpLogTable.CreateScript`), writes
  only the columns the table has and cuts oversized values.

## 2.4.0

### Added

- `ConfigureJwtBearer(Action<JwtBearerOptions>)`: events (`OnTokenValidated`, `OnMessageReceived`…) and any
  `JwtBearerOptions` setting without registering `AddJwtBearer` manually; applied after Rkd.Scalar's settings
  regardless of the call order.
- `IJwtSigningKeyResolver` + `WithJwtSigningKeyResolver<T>()`: validation keys resolved asynchronously by `kid`
  (database, key registry), cached (`KeyCacheDuration`), looked up again for unknown `kid`s (key rotation, throttled
  by `UnknownKeyCacheDuration`) and optionally bound to their issuer (`JwtSigningKey.Issuer`). `Jwt:Issuer` becomes
  optional when every resolved key has an issuer.
- Authentication failures with a `ProblemException` (`context.Fail(RkdError.Unauthorized("CODE", "…"))`) put its
  `code` and `detail` in the 401 problem details.
- `IProblemLogDetails` and `ProblemException.LogDetails` / `WithLogDetails(...)`: technical details written only to
  the log. 4xx log entries include the exception when it has an `InnerException`.
- `RkdProblemDetailsOptions.MapStatus(status, code, detail, title)` and `MapStatus(status, factory)` for body-less
  error responses (404, 405, 415, 401/403…).
- Exceeded form limits (`MultipartBodyLengthLimit`…) return `413` with `code: PAYLOAD_TOO_LARGE` (controllers,
  `ReadFormAsync`, minimal API binding in Development) instead of `500` / a validation error; malformed forms `400`.
- `IFormFile`, `IFormFileCollection` and `List<IFormFile>` are documented as `format: binary` (file picker in
  Scalar), and `[FromForm]` models with files as `multipart/form-data`.
- `IHttpClientBuilder.AddRkdJwtToken(identity)`: outgoing calls authenticated with a cached token from
  `IJwtTokenService` (renewed before expiration, works with async signers).
- `RkdScalarOptions.DarkMode` (`"RkdScalar": { "DarkMode": true }`).
- `[ApiModule]` accepts route parameters (`[ApiModule("tools/{toolId}")]`), left out of the default tag.

### Changed

- `BadHttpRequestException` 413 responses get a generic `detail` outside Development.

## 2.3.0

### Added

- **Error codes**: every problem details response has a machine-readable `code` — the one you set,
  `VALIDATION_ERROR` for validation problems or the status reason phrase (`NOT_FOUND`, `UNAUTHORIZED`,
  `INTERNAL_SERVER_ERROR`…). `IncludeDefaultCodes = false` keeps only explicit codes.
- `RkdError`: `throw RkdError.Conflict("CUSTOMER_ALREADY_EXISTS", "…")` — `BadRequest`, `Unauthorized`,
  `Forbidden`, `NotFound`, `Conflict`, `UnprocessableEntity`, `TooManyRequests`, `Create(status, code)` and
  `Validation(errors)` (same shape as ASP.NET Core validation, for FluentValidation/RuleWeaver/custom rules).
- `RkdResults` / `RkdProblemResult`: return the same problems from controllers (`IActionResult`,
  `ActionResult<T>`) and minimal APIs (`IResult`, `Results<…>`), with or without `WithProblemDetails()`.
- `ProblemException.Code` and `ProblemException.ToProblemDetails()` (reuse in `options.Map<T>` factories).
- **OpenAPI error responses** (`DocumentErrorResponses`, on by default): 400 for operations with input,
  401/403 for protected operations, 429 for rate limited operations and 500 for all, with the
  `application/problem+json` schema documenting `code` and `traceId`; declared error responses
  (`[ProducesResponseType(404)]`…) are moved to `application/problem+json`.

### Changed

- Outside Development, controller JSON conversion errors no longer expose .NET type names
  (`AllowInputFormatterExceptionMessages` follows `IncludeExceptionDetails`), and malformed request details
  are generic.

## 2.2.0

### Added

- `WithJsonNaming(JsonNamingPolicy)`: one call applies the naming policy to controllers (MVC `JsonOptions`),
  minimal APIs and the OpenAPI schemas shown by Scalar (`Http.Json.JsonOptions`), dictionary keys and model
  validation error names.
- `ConfigureJson(Action<JsonSerializerOptions>)`: any other serializer setting (converters, ignore conditions…)
  applied to both JSON settings at once.

## 2.1.0

### Added

- **Standardized errors (RFC 9457)** with `WithProblemDetails(options)`:
  - unhandled exceptions become `500 application/problem+json` without messages or stack traces outside
    Development (`IncludeExceptionDetails` to override);
  - exception mapping by type (`options.Map<TException>(status, title, exposeMessage)` or a factory), most
    specific type wins, 5xx never exposes the message by default;
  - `ProblemException` (plus `NotFound`, `Conflict`, `BadRequest`, `Forbidden`, `UnprocessableEntity`
    shortcuts) to return a problem with custom type and extensions;
  - body-less error responses (unknown routes, 405, 415, 401/403 from authorization) become problems,
    with `[SkipStatusCodePages]` / `HandleStatusCodes` opt-outs;
  - every problem (including `Results.Problem` and model validation) gets `instance` and `traceId`;
    `Customize` adds your own members;
  - always JSON regardless of `Accept`, `Cache-Control: no-store` on exception responses, `499` without
    error logs for aborted requests, same behavior in Development (developer exception page filter);
  - the middleware is registered at the beginning of the pipeline automatically.
- **API modules**: `[ApiModule("billing")]` groups controllers under a standardized route
  (`api/v{version:apiVersion}/[module]/[controller]` with versioning, `api/[module]/[controller]` without),
  uses the module as OpenAPI/Scalar tag (customizable with `Tag`) and applies `[ApiController]`.
  Templates can be changed globally (`WithApiModules(o => o.RouteTemplate = ...)`) or per controller
  (`RouteTemplate = ...`), always with the `[module]` token.

## 2.0.0

Major version with breaking changes — see [MIGRATION.md](MIGRATION.md).

### Changed (breaking)

- **Single namespace**: every public type lives in `Rkd.Scalar`; `AddRkdScalar` / `UseRkdScalar` moved to
  `Microsoft.Extensions.DependencyInjection`, `Microsoft.Extensions.Hosting` and `Microsoft.AspNetCore.Builder`.
- **Renames**: `ScalarBuilder` → `RkdScalarBuilder`, `RkdScalarConfiguration` → `RkdScalarOptions`,
  `WithDefaultJwtLogin` → `WithJwtLoginEndpoint` (with defaults), `JwtTokenResult` → `JwtToken`,
  `GenerateToken(Async)` → `CreateTokenAsync`, `JwtLoginResponse.FromResult` → `FromToken`.
- **Validators** return `CredentialValidationResult` (success with identity, or failure with a reason);
  `ClaimsIdentity` converts implicitly.
- **JWT options**: `JwtSettings` merged into `JwtOptions` (bindable directly); default section `Jwt`;
  `ExpirationInMinutes` (default 60) and `ClockSkewInSeconds` (default 30); `ValidateNotBefore` removed
  (`nbf` always written); `Issuer` / `Audience` validated at startup.
- **Standard JWT claims**: tokens use `sub`, `name`, `role`, `email`… and carry `iat`, `nbf` and `jti`;
  validation maps them back to `ClaimTypes.*`. `UseStandardClaimNames = false` keeps the 1.x format.
- **Login endpoint**: 401 responses are `application/problem+json` with the failure reason.
- `UseRkdScalar` takes `Action<RkdScalarOptions>` (and an optional section name) and returns `WebApplication`.
- Implementation details are no longer public: `BasicAuthParser`, `ScalarUiAuthMiddleware`,
  `ScalarUiProtectionOptions`, `IUiCredentialValidator`, `JwtTokenService`; `JwtLoginRequest` removed.
- Default Scalar title is `API Documentation` (no trailing dot).

### Added

- `JwtToken.TokenId`, `IssuedAt` and `ExpiresAt` (`DateTimeOffset`) for auditing and revocation.
- `CredentialValidationResult.Success(params IEnumerable<Claim>)` shortcut.
- `TimeProvider` support in the token service (registered `TimeProvider` is used when present).

## 1.3.0

### Added

- **Version selector always available**: the Scalar UI lists every API version in its dropdown,
  newest first, with deprecated versions flagged as `(deprecated)`. `/scalar` opens the newest
  non-deprecated version; `/scalar/v1` redirects to the dropdown with `v1` selected (existing links
  keep working). Disable with `RkdScalarConfiguration.VersionSelector = false`.
- Deprecation is read from `[ApiVersion(..., Deprecated = true)]` / `HasDeprecatedApiVersion` on the
  endpoints (Asp.Versioning 10 only reports it through deprecation policies) and from deprecation policies.

### Changed

- README and launch settings now point to `/scalar` instead of `/scalar/v1`.

## 1.2.0

### Added

- **XML comments applied automatically** to every OpenAPI document (all API versions):
  `<summary>`, `<remarks>`, `<param>`, `<returns>` and `<response code>` of controller actions and
  minimal API handlers, plus `<summary>` of models and their properties. The `.xml` documentation
  files are read at runtime, so `builder.Services.AddOpenApi("v1")` is no longer needed in the
  application (keeping it is harmless). Requires `GenerateDocumentationFile` in the API project.
- `WithXmlComments(bool)` to turn the feature off.
- `ConfigureOpenApi(Action<OpenApiOptions>)` to register your own transformers once for every document.

## 1.1.0

### Added

- **Asymmetric JWT**: `JwtOptions` accepts RSA / ECDSA keys (`PrivateKeyPem`, `PrivateKeyPath`,
  `PublicKeyPem`, `PublicKeyPath`), any `SecurityKey` (`SigningKey`, e.g. X509) and extra
  `ValidationKeys` for key rotation. Algorithm (`RS256`, `ES256`…) and `kid` are inferred.
- **OIDC / JWKS validation**: `JwtOptions.Authority` and `MetadataAddress` validate tokens issued by
  Keycloak, Entra ID, Auth0 or any OpenID Connect provider.
- **Async signing**: `IJwtSigner` + `WithJwtSigner<TSigner>()` delegate the signature to a KMS,
  Key Vault or HSM. `IJwtTokenService.GenerateTokenAsync` (default implementation provided, so
  existing implementations keep compiling).
- `WithJwtTokenService<TService>()` to replace the token issuer.
- `WithJwksEndpoint()` publishes the public keys at `/.well-known/jwks.json`.
- `JwtOptions.Algorithm`, `KeyId`, `ClockSkew`, `RequireHttpsMetadata`; `JwtSettings.ExpirationMinutes`,
  `ClockSkewSeconds` and every new key option bindable from appsettings.json.
- `JwtLoginResponse` (`access_token`, `token_type`, `expires_in`, `expires_at`) for your own login endpoints.
- Configuration-based validators, no code required: `WithUiProtection(sectionName)`,
  `WithUiProtection(username, password)`, `WithBasicAuth(sectionName)`, `WithApiKeyAuth(sectionName)`.
- `WithApiKeyAuth<TValidator>(configure)` and `ApiKeyAuthenticationOptions.HeaderName` (custom header).
- `WithDefaultAuthenticationScheme()`: a plain `[Authorize]` accepts Bearer, Basic and API Key.
- `WithOperationSecurity()`: security requirements only on operations that require authorization.
- `WithVersioning(configure, versions)` to customize `ApiVersioningOptions`.
- `WithDefaultJwtLogin<TCredential>(path, rateLimitPolicy)` to use your own rate limiting policy.
- `builder.AddRkdScalar()` (`IHostApplicationBuilder`), `app.UseRkdScalar()` and
  `app.UseRkdScalar(sectionName, configure)` reading the `RkdScalar` configuration section.
- `RkdScalarConfiguration.ScalarRoutePrefix` and `Enabled`.
- `RkdScalarAuthenticationSchemes` constants (`Bearer`, `Basic`, `ApiKey`, `All`).

### Fixed

- The README is now shipped in the package (`PackageReadmeFile`) and shows up in Visual Studio and nuget.org.
- XML documentation is shipped, so IntelliSense shows the API docs.
- A custom `OpenApiRoutePattern` is now passed to Scalar and honored by the UI protection
  (previously the UI kept requesting `/openapi/...` and protection only covered the default routes).
- The default login rate limiter is partitioned per client IP; previously a single client could
  exhaust the limit for everybody.
- The default login endpoint no longer overrides an `OnRejected` handler you configured, and
  sends the real `Retry-After`.
- Authentication handlers, the UI protection middleware and the login endpoint forward the request
  `CancellationToken` to the validators.

### Changed

- `JwtOptions` members are no longer `required` (source and binary compatible); defaults:
  `Expiration` = 1 hour, `ClockSkew` = zero.
- The HMAC signing key is created once instead of on every token.
- Package: SourceLink, deterministic CI builds, package validation against the last published
  version, CI runs on pull requests and skips already published versions.
