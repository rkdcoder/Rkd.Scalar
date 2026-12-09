using System.Net;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Rkd.Scalar.HttpLogging.Postgres;
using Rkd.Scalar.Tests.Helpers;

namespace Rkd.Scalar.Tests.Integration
{
    /// <summary>Application log and retention in PostgreSQL (the real tests need <c>RKD_POSTGRES_TESTS</c>).</summary>
    public class PostgresAppLogTests
    {
        private static readonly string? ConnectionString = Environment.GetEnvironmentVariable("RKD_POSTGRES_TESTS");

        private static CancellationToken Ct => TestContext.Current.CancellationToken;

        private const string Skip = "Set RKD_POSTGRES_TESTS to run the PostgreSQL integration tests.";

        [Fact]
        public void CreateScript_ShouldHaveTheIndexesForTheForge()
        {
            var script = PostgresAppLogTable.CreateScript("app.log");

            script.Should().Contain("CREATE SCHEMA IF NOT EXISTS \"app\";");
            script.Should().Contain("\"ix_app_log_logged_at\" ON \"app\".\"log\" (\"logged_at\")");
            script.Should().Contain("\"ix_app_log_trace_id\"");
            script.Should().Contain("\"ix_app_log_fingerprint\"");
            script.Should().Contain("\"properties\" jsonb NULL");
        }

        [Fact]
        public void CreateScript_ShouldKeepIndexNamesWithin63Characters()
        {
            var script = PostgresAppLogTable.CreateScript("s." + new string('t', 60));

            foreach (var name in script.Split('"').Where(part => part.StartsWith("ix_", StringComparison.Ordinal)))
                name.Length.Should().BeLessThanOrEqualTo(63);
        }

        [Fact]
        public void MissingConnectionString_ShouldFailAtStartup()
        {
            var act = () => TestApp.StartAsync(scalar => scalar.WriteAppLogsToPostgres()).GetAwaiter().GetResult();

            act.Should().Throw<InvalidOperationException>().WithMessage("*ConnectionString*");
        }

        [Fact]
        public async Task MissingConnectionString_WithTheAppLogOff_ShouldStart()
        {
            await using var app = await TestApp.StartAsync(
                scalar => scalar.WriteAppLogsToPostgres(),
                configureApp: web => web.MapGet("/ping", () => "pong"),
                settings: new Dictionary<string, string?> { ["AppLogging:Enabled"] = "false" });

            (await app.Client.GetAsync("/ping", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        [Fact]
        public void Retention_WithInvalidDays_ShouldFailAtStartup()
        {
            var act = () => TestApp.StartAsync(
                scalar => scalar.WriteAppLogsToPostgres("Host=localhost;Username=x;Password=x"),
                settings: new Dictionary<string, string?> { ["AppLogging:Postgres:Retention:Days"] = "0" }).GetAwaiter().GetResult();

            act.Should().Throw<InvalidOperationException>().WithMessage("AppLogging:Postgres:Retention: 'Days'*");
        }

        [Fact]
        public async Task AppLog_ShouldCreateTheTableAndWriteTheEntries()
        {
            Assert.SkipUnless(ConnectionString is not null, Skip);

            var table = $"rkdtests.app_logs_{Guid.NewGuid():N}";
            var quoted = PostgresTableName.Parse(table).Quoted;

            await using (var app = await TestApp.StartAsync(
                scalar => scalar
                    .WithProblemDetails()
                    .WriteAppLogsToPostgres(ConnectionString!, table, createTable: true),
                web =>
                {
                    web.MapGet("/boom", string () => throw new InvalidOperationException("kaboom\0with nul"));
                    web.MapGet("/warn/{id:int}", (int id, ILogger<PostgresAppLogTests> logger) =>
                    {
                        logger.LogWarning("Order {OrderId} is late; Password=secret", id);
                        return "ok";
                    });
                }))
            {
                (await app.Client.GetAsync("/boom", Ct)).StatusCode.Should().Be(HttpStatusCode.InternalServerError);
                await app.Client.GetAsync("/warn/42", Ct);

                await using var connection = new NpgsqlConnection(ConnectionString);
                await connection.OpenAsync(Ct);

                for (var attempt = 0; attempt < 100 && await CountAsync(connection, quoted, "level = 'Warning'") == 0; attempt++)
                    await Task.Delay(100, Ct);
            }

            await using (var connection = new NpgsqlConnection(ConnectionString))
            {
                await connection.OpenAsync(Ct);

                await using var command = new NpgsqlCommand(
                    $"SELECT message, message_template, properties->>'OrderId', fingerprint, request_path, environment FROM {quoted} WHERE level = 'Warning'",
                    connection);
                await using (var reader = await command.ExecuteReaderAsync(Ct))
                {
                    (await reader.ReadAsync(Ct)).Should().BeTrue();
                    reader.GetString(0).Should().Be("Order 42 is late; Password=***");
                    reader.GetString(1).Should().Be("Order {OrderId} is late; Password=***");
                    reader.GetString(2).Should().Be("42");
                    reader.GetString(3).Should().HaveLength(16);
                    reader.GetString(4).Should().Be("/warn/42");
                    reader.GetString(5).Should().Be("Testing");
                }

                await using var error = new NpgsqlCommand(
                    $"SELECT exception_type, exception, trace_id FROM {quoted} WHERE level = 'Error'", connection);
                await using (var reader = await error.ExecuteReaderAsync(Ct))
                {
                    (await reader.ReadAsync(Ct)).Should().BeTrue();
                    reader.GetString(0).Should().Be(typeof(InvalidOperationException).FullName);
                    reader.GetString(1).Should().Contain("kaboomwith nul", "NUL characters are removed");
                    reader.GetString(2).Should().NotBeNullOrEmpty();
                }

                await ExecuteAsync(connection, $"DROP TABLE {quoted}");
            }
        }

        [Fact]
        public async Task WriteFatal_ShouldWriteToPostgres()
        {
            Assert.SkipUnless(ConnectionString is not null, Skip);

            var table = $"rkdtests.app_logs_{Guid.NewGuid():N}";
            var quoted = PostgresTableName.Parse(table).Quoted;

            await using var connection = new NpgsqlConnection(ConnectionString);
            await connection.OpenAsync(Ct);
            await ExecuteAsync(connection, "CREATE SCHEMA IF NOT EXISTS rkdtests");
            await ExecuteAsync(connection, PostgresAppLogTable.CreateScript(table));

            var sink = new PostgresAppLogSink(
                ConnectionString!, new PostgresAppLogOptions { Table = table }, Microsoft.Extensions.Logging.Abstractions.NullLogger<PostgresAppLogSink>.Instance);

            await sink.WriteAsync(
            [
                new AppLogEntry { LoggedAt = DateTimeOffset.UtcNow, Level = LogLevel.Critical, Category = "Rkd.Scalar.Fatal", Message = "stopped" }
            ], Ct);

            (await CountAsync(connection, quoted, "level = 'Critical' AND message = 'stopped'")).Should().Be(1);

            await ExecuteAsync(connection, $"DROP TABLE {quoted}");
        }

        [Fact]
        public async Task Retention_ShouldDeleteOnlyRowsOlderThanTheDays_InBatches()
        {
            Assert.SkipUnless(ConnectionString is not null, Skip);

            var table = $"rkdtests.http_logs_{Guid.NewGuid():N}";
            var quoted = PostgresTableName.Parse(table).Quoted;

            await using var connection = new NpgsqlConnection(ConnectionString);
            await connection.OpenAsync(Ct);
            await ExecuteAsync(connection, "CREATE SCHEMA IF NOT EXISTS rkdtests");
            await ExecuteAsync(connection, PostgresHttpLogTable.CreateScript(table));
            await ExecuteAsync(connection,
                $"INSERT INTO {quoted} (trace_id, started_at, duration_ms, method, path, status_code, is_success, request_body_truncated, response_body_truncated) " +
                "SELECT 't' || g, now() - make_interval(days => CASE WHEN g <= 7 THEN 10 ELSE 1 END), 1, 'GET', '/', 200, true, false, false " +
                "FROM generate_series(1, 12) g");

            var retention = new PostgresLogRetention(ConnectionString!, table, "started_at", "HTTP log",
                new RkdLogRetentionOptions { Days = 7, BatchSize = 2 });

            var result = await retention.PurgeAsync(Ct);

            result.Should().Be(new LogPurgeResult(7, Skipped: false, TimeLimitReached: false));
            (await CountAsync(connection, quoted, "true")).Should().Be(5, "the rows of yesterday stay");
            retention.Name.Should().Be($"HTTP log {quoted} (PostgreSQL)");

            await ExecuteAsync(connection, $"DROP TABLE {quoted}");
        }

        [Fact]
        public async Task Retention_ShouldStopAtTheTimeLimit_AndSkipWhileAnotherInstanceHoldsTheLock()
        {
            Assert.SkipUnless(ConnectionString is not null, Skip);

            var table = $"rkdtests.app_logs_{Guid.NewGuid():N}";
            var quoted = PostgresTableName.Parse(table).Quoted;

            await using var connection = new NpgsqlConnection(ConnectionString);
            await connection.OpenAsync(Ct);
            await ExecuteAsync(connection, "CREATE SCHEMA IF NOT EXISTS rkdtests");
            await ExecuteAsync(connection, PostgresAppLogTable.CreateScript(table));
            await ExecuteAsync(connection,
                $"INSERT INTO {quoted} (logged_at, level, category, message) " +
                "SELECT now() - interval '30 days', 'Warning', 'c', 'm' FROM generate_series(1, 10)");

            var retention = new PostgresLogRetention(ConnectionString!, table, "logged_at", "Application log",
                new RkdLogRetentionOptions { Days = 7, BatchSize = 3, MaxDuration = TimeSpan.FromTicks(1) });

            // Not pooled: closing it must end the session that holds the lock.
            await using (var holder = new NpgsqlConnection(ConnectionString + ";Pooling=false"))
            {
                await holder.OpenAsync(Ct);
                await using var lockCommand = new NpgsqlCommand("SELECT pg_advisory_lock(hashtext(@key))", holder);
                lockCommand.Parameters.AddWithValue("key", retention.LockKey);
                await lockCommand.ExecuteScalarAsync(Ct);

                (await retention.PurgeAsync(Ct)).Should().Be(new LogPurgeResult(0, Skipped: true, TimeLimitReached: false));
            }

            (await retention.PurgeAsync(Ct)).Should().Be(new LogPurgeResult(3, Skipped: false, TimeLimitReached: true));
            (await CountAsync(connection, quoted, "true")).Should().Be(7);

            await ExecuteAsync(connection, $"DROP TABLE {quoted}");
        }

        [Fact]
        public async Task Retention_ShouldBeRegistered_WithItsOwnConnection()
        {
            await using var app = await TestApp.StartAsync(
                scalar => scalar.WriteHttpLogsToPostgres("Host=127.0.0.1;Port=1;Username=writer;Password=x;Timeout=1", "logs.http"),
                settings: new Dictionary<string, string?>
                {
                    ["HttpLogging:Postgres:Retention:Days"] = "7",
                    ["HttpLogging:Postgres:Retention:ConnectionStringName"] = "LogsPurge",
                    ["ConnectionStrings:LogsPurge"] = "Host=127.0.0.1;Port=1;Username=purger;Password=x;Timeout=1"
                });

            var task = app.Services.GetServices<ILogRetentionTask>().Should().ContainSingle().Subject;

            task.Name.Should().Be("HTTP log \"logs\".\"http\" (PostgreSQL)");
            task.Options.Days.Should().Be(7);
        }

        private static async Task<int> CountAsync(NpgsqlConnection connection, string quoted, string where)
        {
            await using var exists = new NpgsqlCommand("SELECT to_regclass(@name) IS NOT NULL", connection);
            exists.Parameters.AddWithValue("name", quoted);

            if (!(bool)(await exists.ExecuteScalarAsync())!)
                return 0;

            await using var command = new NpgsqlCommand($"SELECT count(*)::int FROM {quoted} WHERE {where}", connection);

            return (int)(await command.ExecuteScalarAsync())!;
        }

        private static async Task ExecuteAsync(NpgsqlConnection connection, string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }
    }
}
