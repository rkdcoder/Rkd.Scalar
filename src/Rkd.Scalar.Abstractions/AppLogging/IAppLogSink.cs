namespace Rkd.Scalar
{
    /// <summary>
    /// Destination of the application logs captured by <c>WithAppLogging()</c> (a database, a file, a queue).
    /// Called by a background service, in batches, never by the code that logged: a slow or failing sink never slows
    /// down or breaks the application.
    /// </summary>
    /// <remarks>
    /// May be called at the same time by the background service and by <c>RkdAppLogging.WriteFatal</c> (the application
    /// is stopping because of an unhandled exception), so an implementation must be thread-safe. Exceptions are caught,
    /// the sink is paused for a while and the batch is discarded; the logs of the sink itself never reach the sinks.
    /// </remarks>
    public interface IAppLogSink
    {
        /// <summary>Writes a batch of entries.</summary>
        /// <param name="entries">The entries, in the order they were logged.</param>
        /// <param name="cancellationToken">Signaled when the application stops and the shutdown timeout is over.</param>
        Task WriteAsync(IReadOnlyList<AppLogEntry> entries, CancellationToken cancellationToken);
    }
}
