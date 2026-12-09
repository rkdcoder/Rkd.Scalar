using System.Net;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using Rkd.Scalar.HttpLogging.SqlServer;
using Rkd.Scalar.Tests.Helpers;

namespace Rkd.Scalar.Tests.Integration
{
    /// <summary>Application log and retention in SQL Server (the real tests need <c>RKD_SQLSERVER_TESTS</c>).</summary>
    public class SqlServerAppLogTests
    {
        private static readonly string? ConnectionString = Environment.GetEnvironmentVariable("RKD_SQLSERVER_TESTS");

        private static CancellationToken Ct => TestContext.Current.CancellationToken;

        private const string Skip = "Set RKD_SQLSERVER_TESTS to run the SQL Server integration tests.";

        [Fact]
        public void CreateScript_ShouldHaveTheIndexesForTheForge()
        {
            var script = SqlServerAppLogTable.CreateScript("logs.AppLogs");

            script.Should().Contain("CREATE INDEX [IX_logs_AppLogs_LoggedAt] ON [logs].[AppLogs] ([LoggedAt]);");
            script.Should().Contain("[IX_logs_AppLogs_TraceId]");
            script.Should().Contain("[IX_logs_AppLogs_Fingerprint]");
            script.Should().Contain("[Message] NVARCHAR(MAX) NOT NULL");
        }

        [Fact]
        public void MissingConnectionString_ShouldFailAtStartup()
        {
            var act = () => TestApp.StartAsync(scalar => scalar.WriteAppLogsToSqlServer()).GetAwaiter().GetResult();

            act.Should().Throw<InvalidOperationException>().WithMessage("*ConnectionString*");
        }

        [Fact]
        public async Task MissingConnectionString_WithTheAppLogOff_ShouldStart()
        {
            await using var app = await TestApp.StartAsync(
                scalar => scalar.WriteAppLogsToSqlServer(),
                configureApp: web => web.MapGet("/ping", () => "pong"),
                settings: new Dictionary<string, string?> { ["AppLogging:Enabled"] = "false" });

            (await app.Client.GetAsync("/ping", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        [Fact]
        public async Task AppLog_ShouldCreateTheTableAndWriteTheEntries()
        {
            Assert.SkipUnless(ConnectionString is not null, Skip);

            var table = $"rkdtests.AppLogs_{Guid.NewGuid():N}";
            var quoted = SqlTableName.Parse(table).Quoted;

            await using (var app = await TestApp.StartAsync(
                scalar => scalar.WriteAppLogsToSqlServer(ConnectionString!, table, createTable: true),
                web => web.MapGet("/warn/{id:int}", (int id, ILogger<SqlServerAppLogTests> logger) =>
                {
                    logger.LogWarning("Order {OrderId} is late", id);
                    return "ok";
                })))
            {
                await app.Client.GetAsync("/warn/42", Ct);

                await using var connection = new SqlConnection(ConnectionString);
                await connection.OpenAsync(Ct);

                for (var attempt = 0; attempt < 100 && await CountAsync(connection, quoted, "1 = 1") == 0; attempt++)
                    await Task.Delay(100, Ct);
            }

            await using (var connection = new SqlConnection(ConnectionString))
            {
                await connection.OpenAsync(Ct);

                await using var command = new SqlCommand(
                    $"SELECT [Message], [MessageTemplate], JSON_VALUE([Properties], '$.OrderId'), [Level], [RequestPath] FROM {quoted}", connection);
                await using (var reader = await command.ExecuteReaderAsync(Ct))
                {
                    (await reader.ReadAsync(Ct)).Should().BeTrue();
                    reader.GetString(0).Should().Be("Order 42 is late");
                    reader.GetString(1).Should().Be("Order {OrderId} is late");
                    reader.GetString(2).Should().Be("42");
                    reader.GetString(3).Should().Be("Warning");
                    reader.GetString(4).Should().Be("/warn/42");
                }

                await ExecuteAsync(connection, $"DROP TABLE {quoted}");
            }
        }

        [Fact]
        public async Task Retention_ShouldDeleteOldRowsInBatches_AndSkipWhileAnotherInstanceHoldsTheLock()
        {
            Assert.SkipUnless(ConnectionString is not null, Skip);

            var table = $"rkdtests.HttpLogs_{Guid.NewGuid():N}";
            var quoted = SqlTableName.Parse(table).Quoted;

            await using var connection = new SqlConnection(ConnectionString);
            await connection.OpenAsync(Ct);
            await ExecuteAsync(connection, SqlServerHttpLogTable.CreateScript(table));
            await ExecuteAsync(connection,
                $"INSERT INTO {quoted} ([TraceId], [StartedAt], [DurationMs], [Method], [Path], [StatusCode], [IsSuccess], [RequestBodyTruncated], [ResponseBodyTruncated]) " +
                "SELECT CONCAT('t', n), DATEADD(day, CASE WHEN n <= 7 THEN -10 ELSE -1 END, SYSDATETIMEOFFSET()), 1, 'GET', '/', 200, 1, 0, 0 " +
                "FROM (SELECT TOP (12) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS n FROM sys.all_objects) numbers");

            var retention = new SqlServerLogRetention(ConnectionString!, table, "StartedAt", "HTTP log",
                new RkdLogRetentionOptions { Days = 7, BatchSize = 2 });

            // Not pooled: closing it must end the session that holds the lock.
            await using (var holder = new SqlConnection(ConnectionString + ";Pooling=false"))
            {
                await holder.OpenAsync(Ct);
                await using var lockCommand = new SqlCommand(
                    "EXEC sp_getapplock @Resource = @key, @LockMode = 'Exclusive', @LockOwner = 'Session';", holder);
                lockCommand.Parameters.AddWithValue("@key", retention.LockKey);
                await lockCommand.ExecuteNonQueryAsync(Ct);

                (await retention.PurgeAsync(Ct)).Should().Be(new LogPurgeResult(0, Skipped: true, TimeLimitReached: false));
            }

            (await retention.PurgeAsync(Ct)).Should().Be(new LogPurgeResult(7, Skipped: false, TimeLimitReached: false));
            (await CountAsync(connection, quoted, "1 = 1")).Should().Be(5, "the rows of yesterday stay");

            await ExecuteAsync(connection, $"DROP TABLE {quoted}");
        }

        private static async Task<int> CountAsync(SqlConnection connection, string quoted, string where)
        {
            var literal = quoted.Replace("'", "''", StringComparison.Ordinal);

            await using var command = new SqlCommand(
                $"IF OBJECT_ID(N'{literal}', N'U') IS NULL SELECT 0 ELSE SELECT COUNT(*) FROM {quoted} WHERE {where}", connection);

            return (int)(await command.ExecuteScalarAsync())!;
        }

        private static async Task ExecuteAsync(SqlConnection connection, string sql)
        {
            await using var command = new SqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }
    }
}
