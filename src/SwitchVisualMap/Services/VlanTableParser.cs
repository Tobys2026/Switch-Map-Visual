using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace SwitchVisualMap.Services;

/// <summary>Reads VLAN id to name pairs out of "show vlan" style output.</summary>
public static class VlanTableParser
{
    // Cisco "show vlan brief":  20   printers      active    Gi1/0/5
    private static readonly Regex CiscoRow = new(
        @"^\s*(?<id>\d{1,4})\s+(?<name>\S+)\s+(?:active|act/\S+|suspended|sus/\S+)\b",
        RegexOptions.Compiled | RegexOptions.Multiline | RegexOptions.IgnoreCase);

    // Dell "show vlan":  20   printers   gi1/0/5   ...   (id, then name, then the port columns)
    private static readonly Regex DellRow = new(
        @"^\s*(?<id>\d{1,4})\s+(?<name>\S+)(?:\s{2,}\S|\s*$)",
        RegexOptions.Compiled | RegexOptions.Multiline);

    public static Dictionary<string, string> ParseCisco(string output) => Parse(output, CiscoRow);

    public static Dictionary<string, string> ParseDell(string output) => Parse(output, DellRow);

    private static Dictionary<string, string> Parse(string? output, Regex row)
    {
        var result = new Dictionary<string, string>();
        if (string.IsNullOrWhiteSpace(output)) return result;

        foreach (Match m in row.Matches(output))
        {
            string id = m.Groups["id"].Value.TrimStart('0');
            string name = m.Groups["name"].Value.Trim();
            if (id.Length == 0 || !int.TryParse(id, out int vid) || vid is < 1 or > 4094) continue;

            // A name that is just the id again carries no information (some Dell firmware prints it for unnamed VLANs)
            if (name == id) name = "";

            result.TryAdd(id, name);
        }
        return result;
    }
}
