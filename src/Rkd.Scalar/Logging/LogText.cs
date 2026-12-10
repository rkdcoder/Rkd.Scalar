using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;

namespace Rkd.Scalar.Logging
{
    /// <summary>Redaction and size limits of the texts of the application log and of the HTTP log.</summary>
    internal static partial class LogText
    {
        private const string DefaultMarker = "***";

        /// <summary>
        /// Hides the values of credentials found in a text: <c>Password=...</c> of a connection string,
        /// <c>"client_secret": "..."</c> of a JSON, <c>api_key=...</c> of a URL, <c>Bearer ...</c> of a header.
        /// </summary>
        public static string Redact(string text, string marker = DefaultMarker)
        {
            if (string.IsNullOrEmpty(text))
                return text;

            try
            {
                text = CredentialPattern().Replace(text, match => match.Groups["key"].Value + marker);

                return AuthorizationPattern().Replace(text, match => match.Groups["scheme"].Value + " " + marker);
            }
            catch (RegexMatchTimeoutException)
            {
                // Never write a text whose credentials could not be checked.
                return "[not logged: the text could not be checked for credentials in time]";
            }
        }

        /// <summary>
        /// The text of <paramref name="exception"/> with its stack trace, or only its type and message when its
        /// <c>ToString</c> throws.
        /// </summary>
        public static string ToText(Exception exception)
        {
            try
            {
                return exception.ToString();
            }
            catch
            {
                return $"{exception.GetType().FullName}: {exception.Message}";
            }
        }

        /// <summary>Cuts a text to <paramref name="max"/> characters, never in the middle of a surrogate pair.</summary>
        [return: NotNullIfNotNull(nameof(text))]
        public static string? Cut(string? text, int max)
        {
            if (text is null || text.Length <= max || max <= 0)
                return text;

            var length = char.IsHighSurrogate(text[max - 1]) ? max - 1 : max;

            return string.Concat(text.AsSpan(0, length), "…");
        }

        [GeneratedRegex(
            """(?<key>\b(?:password|passwd|pwd|secret|client[-_]?secret|api[-_]?key|apikey|access[-_]?token|refresh[-_]?token|id[-_]?token|link[-_]?token|private[-_]?key)\b"?\s*[=:]\s*)(?<value>"[^"]*"|'[^']*'|[^;\s,&"'}\]]+)""",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
        private static partial Regex CredentialPattern();

        [GeneratedRegex(
            """\b(?<scheme>Bearer|Basic)\s+[A-Za-z0-9\-._~+/]{8,}=*""",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
        private static partial Regex AuthorizationPattern();
    }
}
