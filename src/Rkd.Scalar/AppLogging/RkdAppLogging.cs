using Microsoft.Extensions.Logging;
using Rkd.Scalar.AppLogging;

namespace Rkd.Scalar
{
    /// <summary>
    /// Writes to the application log (<c>WithAppLogging()</c>) when the application is about to stop because of an
    /// exception, when the queue would never be written.
    /// </summary>
    public static class RkdAppLogging
    {
        internal const string FatalCategory = "Rkd.Scalar.Fatal";

        /// <summary>
        /// Writes a critical entry with <paramref name="exception"/>, and the entries still queued, straight to the
        /// application log sinks, waiting at most <c>AppLogging:ShutdownTimeout</c>. Use it where the application
        /// catches the exception that stops it, typically around <c>app.Run()</c>: a failure at startup (a missing
        /// setting, a database migration) is then in the log too, not only in the console or the event log.
        /// </summary>
        /// <param name="exception">The exception that stops the application.</param>
        /// <param name="message">What was happening. Defaults to "The application stopped because of an unhandled exception.".</param>
        /// <returns>
        /// Whether a sink wrote the entry. <see langword="false"/> when <c>WithAppLogging()</c> is off, the host was
        /// not built yet (no sink exists) or every sink failed. Never throws.
        /// </returns>
        /// <example>
        /// <code>
        /// try
        /// {
        ///     app.Run();
        /// }
        /// catch (Exception exception) when (exception is not HostAbortedException)
        /// {
        ///     RkdAppLogging.WriteFatal(exception, "The application failed to start.");
        ///     throw;
        /// }
        /// </code>
        /// </example>
        public static bool WriteFatal(Exception exception, string? message = null)
        {
            ArgumentNullException.ThrowIfNull(exception);

            var written = false;

            foreach (var pipeline in AppLogPipeline.Active)
            {
                if (!pipeline.Options.Enabled)
                    continue;

                try
                {
                    var entry = pipeline.Create(
                        FatalCategory,
                        LogLevel.Critical,
                        new EventId(67, "Fatal"),
                        message ?? "The application stopped because of an unhandled exception.",
                        exception);

                    written |= pipeline.WriteNow(entry);
                }
                catch
                {
                    // Never throws: the caller is already handling a failure.
                }
            }

            return written;
        }
    }
}
