using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Rkd.Scalar.HttpLogging.SqlServer;

namespace Rkd.Scalar
{
    /// <summary>
    /// Writes the application logs of Rkd.Scalar to SQL Server.
    /// </summary>
    public static class SqlServerAppLogBuilderExtensions
    {
        /// <summary>Configuration section of <see cref="SqlServerAppLogOptions"/>.</summary>
        public const string SectionName = "AppLogging:SqlServer";

        /// <summary>
        /// Writes the application logs (<c>WithAppLogging()</c>, enabled with its defaults when needed) to SQL Server,
        /// in batches, from a background service. Options come from the <c>AppLogging:SqlServer</c> section, then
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
        ///     .WriteAppLogsToSqlServer(o =>
        ///     {
        ///         o.ConnectionStringName = "Logs";
        ///         o.Table = "logs.AppLogs";
        ///         o.CreateTable = true;
        ///     });
        /// </code>
        /// </example>
        public static RkdScalarBuilder WriteAppLogsToSqlServer(
            this RkdScalarBuilder builder,
            Action<SqlServerAppLogOptions>? configure = null)
        {
            ArgumentNullException.ThrowIfNull(builder);

            var options = new SqlServerAppLogOptions();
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
                throw new InvalidOperationException("WriteAppLogsToSqlServer: 'CommandTimeoutSeconds' cannot be negative.");

            SqlTableName.Parse(options.Table);

            if (string.IsNullOrWhiteSpace(connectionString))
            {
                // Application log turned off ("AppLogging": { "Enabled": false }): nothing is ever written.
                var enabled = true;
                builder.WithAppLogging(o => enabled = o.Enabled);

                if (!enabled)
                    return builder;

                throw new InvalidOperationException(
                    "WriteAppLogsToSqlServer: set ConnectionString, or ConnectionStringName with an entry in ConnectionStrings " +
                    $"(in code or in the '{SectionName}' section), or turn the application log off with 'AppLogging:Enabled' = false.");
            }

            builder.WithAppLogSink(services => new SqlServerAppLogSink(
                connectionString, options, services.GetRequiredService<ILogger<SqlServerAppLogSink>>()));

            SqlServerLogRetention.Register(
                builder, options.Retention, $"{SectionName}:Retention", connectionString, options.Table, "LoggedAt", "Application log");

            return builder;
        }

        /// <summary>
        /// Writes the application logs to SQL Server, in <paramref name="table"/> (<c>dbo.AppLogs</c> by default).
        /// </summary>
        /// <param name="builder">The Rkd.Scalar builder.</param>
        /// <param name="connectionString">SQL Server connection string.</param>
        /// <param name="table">Table, optionally with schema.</param>
        /// <param name="createTable">Creates the table on the first write when it does not exist.</param>
        /// <returns>The same builder.</returns>
        public static RkdScalarBuilder WriteAppLogsToSqlServer(
            this RkdScalarBuilder builder,
            string connectionString,
            string table = "dbo.AppLogs",
            bool createTable = false)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

            return builder.WriteAppLogsToSqlServer(o =>
            {
                o.ConnectionString = connectionString;
                o.Table = table;
                o.CreateTable = createTable;
            });
        }
    }
}
