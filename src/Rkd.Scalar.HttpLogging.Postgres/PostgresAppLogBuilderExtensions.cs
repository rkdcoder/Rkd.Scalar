using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Rkd.Scalar.HttpLogging.Postgres;

namespace Rkd.Scalar
{
    /// <summary>
    /// Writes the application logs of Rkd.Scalar to PostgreSQL.
    /// </summary>
    public static class PostgresAppLogBuilderExtensions
    {
        /// <summary>Configuration section of <see cref="PostgresAppLogOptions"/>.</summary>
        public const string SectionName = "AppLogging:Postgres";

        /// <summary>
        /// Writes the application logs (<c>WithAppLogging()</c>, enabled with its defaults when needed) to PostgreSQL,
        /// in batches, from a background service. Options come from the <c>AppLogging:Postgres</c> section, then
        /// <paramref name="configure"/>. With <c>AppLogging:Enabled</c> = <see langword="false"/>, the connection
        /// string is not required.
        /// </summary>
        /// <param name="builder">The Rkd.Scalar builder.</param>
        /// <param name="configure">Connection, table and table creation.</param>
        /// <returns>The same builder.</returns>
        /// <example>
        /// <code>
        /// builder.AddRkdScalar()
        ///     .WithAppLogging()
        ///     .WriteAppLogsToPostgres(o =>
        ///     {
        ///         o.ConnectionStringName = "Logs";
        ///         o.Table = "logs.app_logs";
        ///         o.CreateTable = true;
        ///     });
        /// </code>
        /// </example>
        public static RkdScalarBuilder WriteAppLogsToPostgres(
            this RkdScalarBuilder builder,
            Action<PostgresAppLogOptions>? configure = null)
        {
            ArgumentNullException.ThrowIfNull(builder);

            var options = new PostgresAppLogOptions();
            var section = builder.Configuration.GetSection(SectionName);

            if (section.Exists())
                section.Bind(options);

            configure?.Invoke(options);

            var connectionString = !string.IsNullOrWhiteSpace(options.ConnectionString)
                ? options.ConnectionString
                : !string.IsNullOrWhiteSpace(options.ConnectionStringName)
                    ? builder.Configuration.GetConnectionString(options.ConnectionStringName)
                    : null;

            if (options.CommandTimeoutSeconds < 0)
                throw new InvalidOperationException("WriteAppLogsToPostgres: 'CommandTimeoutSeconds' cannot be negative.");

            PostgresTableName.Parse(options.Table);

            if (string.IsNullOrWhiteSpace(connectionString))
            {
                // Application log turned off ("AppLogging": { "Enabled": false }): nothing is ever written.
                var enabled = true;
                builder.WithAppLogging(o => enabled = o.Enabled);

                if (!enabled)
                    return builder;

                throw new InvalidOperationException(
                    "WriteAppLogsToPostgres: set ConnectionString, or ConnectionStringName with an entry in ConnectionStrings " +
                    $"(in code or in the '{SectionName}' section), or turn the application log off with 'AppLogging:Enabled' = false.");
            }

            builder.WithAppLogSink(services => new PostgresAppLogSink(
                connectionString, options, services.GetRequiredService<ILogger<PostgresAppLogSink>>()));

            PostgresLogRetention.Register(
                builder, options.Retention, $"{SectionName}:Retention", connectionString, options.Table, "logged_at", "Application log");

            return builder;
        }

        /// <summary>
        /// Writes the application logs to PostgreSQL, in <paramref name="table"/> (<c>public.app_logs</c> by default).
        /// </summary>
        /// <param name="builder">The Rkd.Scalar builder.</param>
        /// <param name="connectionString">PostgreSQL connection string.</param>
        /// <param name="table">Table, optionally with schema.</param>
        /// <param name="createTable">Creates the table on the first write when it does not exist.</param>
        /// <returns>The same builder.</returns>
        public static RkdScalarBuilder WriteAppLogsToPostgres(
            this RkdScalarBuilder builder,
            string connectionString,
            string table = "public.app_logs",
            bool createTable = false)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

            return builder.WriteAppLogsToPostgres(o =>
            {
                o.ConnectionString = connectionString;
                o.Table = table;
                o.CreateTable = createTable;
            });
        }
    }
}
