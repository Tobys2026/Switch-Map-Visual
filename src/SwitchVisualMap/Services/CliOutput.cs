using System.Text.RegularExpressions;

namespace SwitchVisualMap.Services;

public static class CliOutput
{
    private static readonly Regex ErrorKeywordRegex = new(
        @"Invalid input|Invalid parameter|invalid command|Unrecognized command|parameter error",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // IOS-style error lines start with '%' ("% Incomplete command.", "% CDP is not enabled").
    // Syslog lines also start with '%' but look like %FACILITY-SEVERITY-MNEMONIC, so exclude those.
    private static readonly Regex PercentErrorLineRegex = new(
        @"^\s*%(?!\s*[A-Z0-9_]+-[0-7A-Z]-[A-Za-z0-9_]+\s*:)",
        RegexOptions.Compiled | RegexOptions.Multiline);

    /// <summary>True if the output is empty or is the switch rejecting/not supporting the command.</summary>
    public static bool IsErrorResponse(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
            return true;

        return ErrorKeywordRegex.IsMatch(output) || PercentErrorLineRegex.IsMatch(output);
    }
}
