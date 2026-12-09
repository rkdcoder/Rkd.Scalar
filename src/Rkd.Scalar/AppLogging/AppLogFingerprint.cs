using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace Rkd.Scalar.AppLogging
{
    /// <summary>
    /// A short hash that is the same for every occurrence of the same problem, so they can be counted and grouped:
    /// category, exception types and the methods of the stack trace (no line numbers, no messages, which change
    /// between occurrences), or category, event and message template when there is no exception.
    /// </summary>
    internal static class AppLogFingerprint
    {
        private const int MaxFrames = 10;

        private const int MaxInnerExceptions = 5;

        public static string Compute(string category, int eventId, string? template, string message, Exception? exception)
        {
            var key = new StringBuilder(256).Append(category).Append('|');

            if (exception is null)
            {
                key.Append(eventId).Append('|').Append(template ?? message);
            }
            else
            {
                AppendException(key, exception);

                var inner = exception.InnerException;

                for (var i = 0; inner is not null && i < MaxInnerExceptions; i++, inner = inner.InnerException)
                    key.Append("|inner:").Append(inner.GetType().FullName);
            }

            Span<byte> hash = stackalloc byte[32];
            SHA256.HashData(Encoding.UTF8.GetBytes(key.ToString()), hash);

            return Convert.ToHexStringLower(hash[..8]);
        }

        private static void AppendException(StringBuilder key, Exception exception)
        {
            key.Append(exception.GetType().FullName);

            try
            {
                var frames = new StackTrace(exception, fNeedFileInfo: false).GetFrames();

                foreach (var frame in frames.Take(MaxFrames))
                {
                    if (frame.GetMethod() is { } method)
                        key.Append('|').Append(method.DeclaringType?.FullName).Append('.').Append(method.Name);
                }
            }
            catch
            {
                // Without the stack trace, the exception type alone still groups the occurrences.
            }
        }
    }
}
