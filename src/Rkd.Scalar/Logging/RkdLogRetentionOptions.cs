namespace Rkd.Scalar
{
    /// <summary>
    /// Automatic purge of a log table: rows older than <see cref="Days"/> are deleted in small batches, every
    /// <see cref="Interval"/>, by a background service. Off unless <see cref="Days"/> is set. Bound from the
    /// <c>Retention</c> section of each destination (e.g. <c>HttpLogging:Postgres:Retention</c>).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Safe with several instances of the application on the same table: only the one that holds a lock in the
    /// database (an advisory lock in PostgreSQL, an application lock in SQL Server) purges; the others skip that run.
    /// The cut is computed by the database clock, never by the clock of the server running the application.
    /// </para>
    /// <para>
    /// Each batch is a short statement of its own, so the table is never locked for long and the writes of the log go
    /// on during the purge. A run stops after <see cref="MaxDuration"/> and the next one comes sooner, until the
    /// backlog is gone.
    /// </para>
    /// </remarks>
    /// <example>
    /// <code>
    /// "HttpLogging": {
    ///   "Postgres": {
    ///     "ConnectionStringName": "Logs",
    ///     "Retention": { "Days": 7 }
    ///   }
    /// }
    /// </code>
    /// </example>
    public sealed class RkdLogRetentionOptions
    {
        /// <summary>
        /// How many days of log are kept; older rows are deleted. <see langword="null"/> (the default) turns the purge
        /// off. At least 1.
        /// </summary>
        public int? Days { get; set; }

        /// <summary>Rows deleted per statement. Defaults to 5,000 (1 to 100,000).</summary>
        public int BatchSize { get; set; } = 5_000;

        /// <summary>Time between two runs. Defaults to 1 hour (at least 1 minute).</summary>
        public TimeSpan Interval { get; set; } = TimeSpan.FromHours(1);

        /// <summary>
        /// Longest run; what is left is deleted by the next run, which then comes after 1 minute instead of
        /// <see cref="Interval"/>. Defaults to 1 minute.
        /// </summary>
        public TimeSpan MaxDuration { get; set; } = TimeSpan.FromMinutes(1);

        /// <summary>Timeout of each delete statement, in seconds. Defaults to 60.</summary>
        public int CommandTimeoutSeconds { get; set; } = 60;

        /// <summary>
        /// Connection string of an account allowed to delete from the table, when the account that writes the log is
        /// not (it should only insert). Defaults to the connection of the destination. Use
        /// <see cref="ConnectionStringName"/> to read it from <c>ConnectionStrings</c>.
        /// </summary>
        public string? ConnectionString { get; set; }

        /// <summary>Name of an entry of the <c>ConnectionStrings</c> section (used when <see cref="ConnectionString"/> is empty).</summary>
        public string? ConnectionStringName { get; set; }

        /// <summary>
        /// Delay before the first run. <see langword="null"/>: a random time between 1 and 10 minutes after the start
        /// (never longer than <see cref="Interval"/>), so a restart is not slowed down and several instances do not
        /// start together.
        /// </summary>
        internal TimeSpan? FirstRunDelay { get; set; }

        /// <summary>Checks the values; <paramref name="section"/> names the setting in the messages.</summary>
        /// <exception cref="InvalidOperationException">A value is out of range.</exception>
        public void Validate(string section)
        {
            if (Days is null)
                return;

            if (Days < 1)
                throw new InvalidOperationException($"{section}: 'Days' must be at least 1 (or null, to keep the log forever).");

            if (BatchSize is < 1 or > 100_000)
                throw new InvalidOperationException($"{section}: 'BatchSize' must be between 1 and 100000.");

            if (Interval < TimeSpan.FromMinutes(1))
                throw new InvalidOperationException($"{section}: 'Interval' must be at least 1 minute.");

            if (MaxDuration <= TimeSpan.Zero)
                throw new InvalidOperationException($"{section}: 'MaxDuration' must be greater than zero.");

            if (CommandTimeoutSeconds < 0)
                throw new InvalidOperationException($"{section}: 'CommandTimeoutSeconds' cannot be negative.");
        }
    }

    /// <summary>
    /// A log table purged by <see cref="RkdLogRetentionOptions"/>. The destination packages implement it; the
    /// background service of Rkd.Scalar decides when it runs.
    /// </summary>
    public interface ILogRetentionTask
    {
        /// <summary>What is purged, for the logs (e.g. <c>HTTP log "public"."http_logs" (PostgreSQL)</c>).</summary>
        string Name { get; }

        /// <summary>The retention settings.</summary>
        RkdLogRetentionOptions Options { get; }

        /// <summary>
        /// Deletes the rows older than <see cref="RkdLogRetentionOptions.Days"/>, in batches, for at most
        /// <see cref="RkdLogRetentionOptions.MaxDuration"/>; skips the run when another instance holds the lock.
        /// </summary>
        /// <param name="cancellationToken">Signaled when the application stops.</param>
        /// <returns>What was done.</returns>
        Task<LogPurgeResult> PurgeAsync(CancellationToken cancellationToken);
    }

    /// <summary>Result of one run of an <see cref="ILogRetentionTask"/>.</summary>
    /// <param name="Deleted">Rows deleted.</param>
    /// <param name="Skipped">Another instance of the application was purging the same table: nothing was done.</param>
    /// <param name="TimeLimitReached">The run stopped at <see cref="RkdLogRetentionOptions.MaxDuration"/> with rows still to delete.</param>
    public sealed record LogPurgeResult(long Deleted, bool Skipped, bool TimeLimitReached);
}
