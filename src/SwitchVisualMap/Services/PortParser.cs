using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using SwitchVisualMap.Models;

namespace SwitchVisualMap.Services;

public class PortParser : IPortParser
{
    // Regex matching show interfaces status columns
    // Columns: Port, Name (optional), Status, Vlan, Duplex, Speed, Type (optional)
    private static readonly Regex PortLineRegex = new Regex(
        @"^\s*(?<port>\S+)\s+(?:(?<name>.+?)\s+)?(?<status>[a-zA-Z0-9-]+)\s+(?<vlan>\d+|trunk|routed|unassigned|pvlan\s+prom)\s+(?<duplex>\S+)\s+(?<speed>\S+)(?:\s+(?<type>.*))?$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // Regex matching show mac address-table rows
    // Format:  10    0014.2201.2345    DYNAMIC     Fa0/1
    private static readonly Regex MacLineRegex = new Regex(
        @"^\s*(?<vlan>\S+)\s+(?<mac>(?:[0-9a-fA-F]{2}[:\-]){5}[0-9a-fA-F]{2}|[0-9a-fA-F]{4}\.[0-9a-fA-F]{4}\.[0-9a-fA-F]{4}|[0-9a-fA-F]{12})\s+(?<type>\S+)\s+(?<port>.+?)\s*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public List<PortInfo> ParseStatus(string showInterfacesStatusOutput)
    {
        var ports = new List<PortInfo>();
        if (string.IsNullOrWhiteSpace(showInterfacesStatusOutput))
            return ports;

        var lines = showInterfacesStatusOutput.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        foreach (var line in lines)
        {
            try
            {
                var trimmedLine = line.Trim();
                if (string.IsNullOrEmpty(trimmedLine))
                    continue;

                var match = PortLineRegex.Match(trimmedLine);
                if (match.Success)
                {
                    string portName = match.Groups["port"].Value.Trim();
                    if (!IsValidPortName(portName))
                        continue;

                    ports.Add(new PortInfo
                    {
                        PortName = portName,
                        Description = match.Groups["name"].Success ? match.Groups["name"].Value.Trim() : string.Empty,
                        Status = match.Groups["status"].Value.Trim().ToLower(),
                        Vlan = match.Groups["vlan"].Value.Trim(),
                        Duplex = match.Groups["duplex"].Value.Trim(),
                        Speed = match.Groups["speed"].Value.Trim(),
                        Type = match.Groups["type"].Success ? match.Groups["type"].Value.Trim() : string.Empty
                    });
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to parse port status line '{line}': {ex.Message}");
            }
        }
        return ports;
    }

    public List<(string PortName, string MacAddress, string Vlan)> ParseMacAddresses(string macTableOutput)
    {
        var macList = new List<(string PortName, string MacAddress, string Vlan)>();
        if (string.IsNullOrWhiteSpace(macTableOutput))
            return macList;

        var lines = macTableOutput.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        foreach (var line in lines)
        {
            try
            {
                var trimmedLine = line.Trim();
                if (string.IsNullOrEmpty(trimmedLine))
                    continue;

                var match = MacLineRegex.Match(trimmedLine);
                if (match.Success)
                {
                    macList.Add((
                        PortName: match.Groups["port"].Value.Trim(),
                        MacAddress: FormatMacAddress(match.Groups["mac"].Value.Trim()),
                        Vlan: match.Groups["vlan"].Value.Trim()
                    ));
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to parse MAC line '{line}': {ex.Message}");
            }
        }
        return macList;
    }

    public static string FormatMacAddress(string rawMac)
    {
        if (string.IsNullOrWhiteSpace(rawMac))
            return string.Empty;

        // Strip any characters that are not hex digits
        var hexChars = new List<char>();
        foreach (char c in rawMac)
        {
            if ((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F'))
            {
                hexChars.Add(char.ToUpperInvariant(c));
            }
        }
        string clean = new string(hexChars.ToArray());

        if (clean.Length == 12)
        {
            return $"{clean.Substring(0, 2)}:{clean.Substring(2, 2)}:{clean.Substring(4, 2)}:{clean.Substring(6, 2)}:{clean.Substring(8, 2)}:{clean.Substring(10, 2)}";
        }

        return clean;
    }


    public Dictionary<string, string> ParseVlanNames(string vlanOutput) => VlanTableParser.ParseCisco(vlanOutput);

    public string NormalizePortName(string portName)
    {
        if (string.IsNullOrEmpty(portName))
            return string.Empty;

        string name = portName.Replace(" ", "").Trim();

        // Convert full interface names to standard abbreviations for robust matching
        if (name.StartsWith("FastEthernet", StringComparison.OrdinalIgnoreCase))
            return "Fa" + name.Substring("FastEthernet".Length);
        if (name.StartsWith("GigabitEthernet", StringComparison.OrdinalIgnoreCase))
            return "Gi" + name.Substring("GigabitEthernet".Length);
        if (name.StartsWith("TenGigabitEthernet", StringComparison.OrdinalIgnoreCase))
            return "Te" + name.Substring("TenGigabitEthernet".Length);
        if (name.StartsWith("Port-channel", StringComparison.OrdinalIgnoreCase))
            return "Po" + name.Substring("Port-channel".Length);

        // Standardize capitalizations of abbreviations
        if (name.StartsWith("fa", StringComparison.OrdinalIgnoreCase))
            return "Fa" + name.Substring(2);
        if (name.StartsWith("gi", StringComparison.OrdinalIgnoreCase))
            return "Gi" + name.Substring(2);
        if (name.StartsWith("te", StringComparison.OrdinalIgnoreCase))
            return "Te" + name.Substring(2);
        if (name.StartsWith("po", StringComparison.OrdinalIgnoreCase))
            return "Po" + name.Substring(2);

        return name;
    }

    private bool IsValidPortName(string portName)
    {
        if (string.IsNullOrEmpty(portName))
            return false;

        string name = portName.ToLowerInvariant();
        return name.StartsWith("fa") ||
               name.StartsWith("gi") ||
               name.StartsWith("te") ||
               name.StartsWith("po") ||
               name.StartsWith("eth");
    }

    private static bool IsSameHostname(string deviceId, string ownHostname)
    {
        if (string.IsNullOrEmpty(deviceId) || string.IsNullOrEmpty(ownHostname))
            return false;

        // Strip domain suffix (e.g. "Switch.domain.com" -> "Switch")
        string cleanDevice = deviceId.Split('.')[0].Trim();
        string cleanOwn = ownHostname.Split('.')[0].Trim();

        // Strip any prompt characters or command mode suffix (e.g. "Switch(config)" -> "Switch")
        cleanDevice = Regex.Replace(cleanDevice, @"\([^)]*\)", "").Trim();
        cleanOwn = Regex.Replace(cleanOwn, @"\([^)]*\)", "").Trim();

        return cleanDevice.Equals(cleanOwn, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Parses CDP neighbour detail output and returns a list of normalised local
    /// port names where the switch is seeing itself as a neighbour (loopback condition).
    /// </summary>
    public List<string> ParseCdpLoopbackPorts(string cdpOutput, string ownHostname, string ownMac = "")
    {
        var loopbackPorts = new List<string>();

        if (string.IsNullOrWhiteSpace(cdpOutput) || string.IsNullOrWhiteSpace(ownHostname))
            return loopbackPorts;

        // Split into per-neighbour blocks on the separator line
        var deviceBlocks = Regex.Split(cdpOutput, @"-{5,}");

        foreach (var block in deviceBlocks)
        {
            var deviceIdMatch = Regex.Match(block,
                @"(?:Device ID|System Name|SysName):\s*(\S+)",
                RegexOptions.IgnoreCase);

            var interfaceMatch = Regex.Match(block,
                @"(?:Interface|Local Interface):\s*([a-zA-Z0-9/.-]+)",
                RegexOptions.IgnoreCase);

            if (deviceIdMatch.Success && interfaceMatch.Success)
            {
                string deviceId = deviceIdMatch.Groups[1].Value.Trim();
                string localPort = interfaceMatch.Groups[1].Value.Trim();

                if (IsSameHostname(deviceId, ownHostname))
                {
                    loopbackPorts.Add(NormalizePortName(localPort));
                }
            }
        }

        // If no loopbacks were found, try parsing summary line-by-line
        if (loopbackPorts.Count == 0)
        {
            var lines = cdpOutput.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            var summaryInterfaceRegex = new Regex(
                @"\b(?<type>Fa|Gi|Te|Fast|Gig|Ten|Eth|Po|FastEthernet|GigabitEthernet|TenGigabitEthernet)\s*(?<num>\d+(?:/\d+)*)\b",
                RegexOptions.IgnoreCase);

            foreach (var line in lines)
            {
                var trimmed = line.Trim();
                if (string.IsNullOrEmpty(trimmed) ||
                    trimmed.Contains("Capability", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.Contains("Device ID", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.Contains("Local Intrfce", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var parts = trimmed.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length > 0)
                {
                    string neighborId = parts[0];
                    if (IsSameHostname(neighborId, ownHostname))
                    {
                        var matches = summaryInterfaceRegex.Matches(trimmed);
                        foreach (Match m in matches)
                        {
                            string matchedType = m.Groups["type"].Value;
                            string matchedNum = m.Groups["num"].Value;
                            string rawPortName = matchedType + matchedNum;
                            string normalized = NormalizePortName(rawPortName);
                            if (!loopbackPorts.Contains(normalized, StringComparer.OrdinalIgnoreCase))
                            {
                                loopbackPorts.Add(normalized);
                            }
                        }
                    }
                }
            }
        }

        return loopbackPorts;
    }
}
