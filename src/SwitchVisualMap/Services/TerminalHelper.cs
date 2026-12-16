using System.Text;
using System.Text.RegularExpressions;

namespace SwitchVisualMap.Services;

public static class TerminalHelper
{
    private static readonly Regex AnsiRegex = new Regex(
        @"\x1B(?:[@-Z\\-_]|\[[0-?]*[ -/]*[@-~])",
        RegexOptions.Compiled);

    private static readonly Regex SyslogRegex = new Regex(
        @"(?m)^.*%[A-Z0-9_]+-(?:[0-7]|[A-Z])-[A-Za-z0-9_]+:.*$\r?\n?",
        RegexOptions.Compiled);

    public static string StripAnsiEscapeCodes(string input)
    {
        if (string.IsNullOrEmpty(input))
            return string.Empty;

        return AnsiRegex.Replace(input, string.Empty);
    }

    public static string CleanOutput(string input)
    {
        if (string.IsNullOrEmpty(input))
            return string.Empty;

        // Strip non-ASCII and control characters (except standard whitespace and ANSI ESC)
        var sanitized = new StringBuilder(input.Length);
        foreach (char c in input)
        {
            if ((c >= 32 && c <= 126) || c == '\n' || c == '\r' || c == '\t' || c == '\b' || c == '\x1B')
            {
                sanitized.Append(c);
            }
        }
        string inputToProcess = sanitized.ToString();

        // Strip ANSI escape sequences
        string stripped = StripAnsiEscapeCodes(inputToProcess);

        // Strip Cisco syslog messages
        stripped = SyslogRegex.Replace(stripped, string.Empty);

        // Process backspaces (ASCII 8)
        var sb = new StringBuilder();
        foreach (char c in stripped)
        {
            if (c == '\x08')
            {
                if (sb.Length > 0)
                {
                    sb.Length--;
                }
            }
            else
            {
                if (c != '\x1B' && c != '\x08')
                {
                    sb.Append(c);
                }
            }
        }

        return sb.ToString();
    }
}
