using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using SwitchVisualMap.Models;

namespace SwitchVisualMap.Services;

public class DellPortParser : IPortParser
{
    // Link-state words the switch actually prints. Formats A and B are told apart from each other (and from the
    // Cisco-like format) only by column count, so without pinning this field any row with the right number of
    // words - e.g. a two-word port description - would be mis-parsed as one of them.
    private const string LinkState =
        @"(?:up|down|connected|notconnect|not-connected|disabled|err-disabled|errdisabled|suspended|inactive|not\s?present)";

    // Dell PowerConnect 5548 "show interfaces status" 9-column format (Format A):
    // Columns: Port, Type, Duplex, Speed, Neg, Flow Ctrl, Link State, Back Pres, Mdlx Mode
    // gi1/0/1   1G-Copper  --      --     --   --    Down       --     --
    private static readonly Regex PortLineRegexA = new Regex(
        @"^\s*(?<port>(?:\d+/)?(?:gi|g|te|xg|fa|e|po|eth|ethernet)\s*\d+(?:/\d+)*)\s+(?<type>\S+)\s+(?<duplex>\S+)\s+(?<speed>\S+)\s+(?<autoneg>\S+)\s+(?<flowctrl>\S+)\s+(?<status>" + LinkState + @")\s+(?<backpres>\S+)\s+(?<mdlx>\S+)\s*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // Dell PowerConnect 5548 "show interfaces status" 7-column format (Format B):
    // Columns: Port, Description, Duplex, Speed, Neg, Link-State, Flow-Ctrl
    // gi1/0/1   Uplink to Core     Full   1000  Auto  Up         Off
    private static readonly Regex PortLineRegexB = new Regex(
        @"^\s*(?<port>(?:\d+/)?(?:gi|g|te|xg|fa|e|po|eth|ethernet)\s*\d+(?:/\d+)*)\s+(?<desc>.*?)\s+(?<duplex>\S+)\s+(?<speed>\S+)\s+(?<autoneg>\S+)\s+(?<status>" + LinkState + @")\s+(?<flowctrl>\S+)\s*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // Dell "show interfaces status" alternate format (more Cisco-like on some firmware):
    // gi1    myport    connected    1    a-full  a-1000   1000BaseSX
    private static readonly Regex PortLineAltRegex = new Regex(
        @"^\s*(?<port>(?:\d+/)?(?:gi|g|te|xg|fa|e|po|eth|ethernet)\s*\d+(?:/\d+)*)\s+(?:(?<name>.+?)\s+)?(?<status>[a-zA-Z0-9-]+)\s+(?<vlan>\d+|trunk|routed|unassigned|pvlan\s+prom)\s+(?<duplex>\S+)\s+(?<speed>\S+)(?:\s+(?<type>.*))?$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // Base regex to extract VLAN and MAC address.
    private static readonly Regex MacBaseRegex = new Regex(
        @"^\s*(?<vlan>\S+)\s+(?<mac>(?:[0-9a-fA-F]{2}[:\-]){5}[0-9a-fA-F]{2}|[0-9a-fA-F]{4}\.[0-9a-fA-F]{4}\.[0-9a-fA-F]{4}|[0-9a-fA-F]{12})",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly HashSet<string> KnownMacTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "dynamic", "static", "self", "secure", "system", "learned", "permanent"
    };

    // Dell LLDP neighbors detail block markers
    private static readonly Regex LldpDeviceIdRegex = new Regex(
        @"(?:Device ID|System Name|SysName):\s*(\S+)", RegexOptions.IgnoreCase);
    private static readonly Regex LldpLocalPortRegex = new Regex(
        @"(?:Interface|Local Interface):\s*(\S+)", RegexOptions.IgnoreCase);

    private static readonly Regex DellPortNameRegex = new Regex(
        @"^(?:(?<unit>\d+)/)?(?<type>gi|g|te|xg|fa|e|po|eth|ethernet)\s*(?<num>\d+)(?<suffix>(?:/\d+)*)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>
    /// The 9- and 7-column "show interfaces status" layouts carry no VLAN column, so the VLAN is genuinely unknown
    /// here. Reporting "1" would be wrong for any port that isn't in the default VLAN.
    /// </summary>
    public const string UnknownVlan = "n/a";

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
                var trimmed = line.Trim();
                if (string.IsNullOrEmpty(trimmed))
                    continue;

                // Try standard Dell 9-column format (Format A)
                var match = PortLineRegexA.Match(trimmed);
                if (match.Success)
                {
                    ports.Add(new PortInfo
                    {
                        PortName = NormalizePortName(match.Groups["port"].Value.Trim()),
                        Description = string.Empty,
                        Status = NormalizeStatus(match.Groups["status"].Value.Trim()),
                        Vlan = UnknownVlan,
                        Duplex = match.Groups["duplex"].Value.Trim(),
                        Speed = match.Groups["speed"].Value.Trim(),
                        Type = match.Groups["type"].Value.Trim()
                    });
                    continue;
                }

                // Try standard Dell 7-column format (Format B)
                match = PortLineRegexB.Match(trimmed);
                if (match.Success)
                {
                    ports.Add(new PortInfo
                    {
                        PortName = NormalizePortName(match.Groups["port"].Value.Trim()),
                        Description = match.Groups["desc"].Success ? match.Groups["desc"].Value.Trim() : string.Empty,
                        Status = NormalizeStatus(match.Groups["status"].Value.Trim()),
                        Vlan = UnknownVlan,
                        Duplex = match.Groups["duplex"].Value.Trim(),
                        Speed = match.Groups["speed"].Value.Trim(),
                        Type = string.Empty
                    });
                    continue;
                }

                // Try alternate (Cisco-like) format last
                match = PortLineAltRegex.Match(trimmed);
                if (match.Success)
                {
                    ports.Add(new PortInfo
                    {
                        PortName = NormalizePortName(match.Groups["port"].Value.Trim()),
                        Description = match.Groups["name"].Success ? match.Groups["name"].Value.Trim() : string.Empty,
                        Status = NormalizeStatus(match.Groups["status"].Value.Trim()),
                        Vlan = match.Groups["vlan"].Success ? match.Groups["vlan"].Value.Trim() : "1",
                        Duplex = match.Groups["duplex"].Value.Trim(),
                        Speed = match.Groups["speed"].Value.Trim(),
                        Type = match.Groups["type"].Success ? match.Groups["type"].Value.Trim() : string.Empty
                    });
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to parse Dell port status line '{line}': {ex.Message}");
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
                var trimmed = line.Trim();
                if (string.IsNullOrEmpty(trimmed))
                    continue;

                var baseMatch = MacBaseRegex.Match(trimmed);
                if (baseMatch.Success)
                {
                    string vlan = baseMatch.Groups["vlan"].Value.Trim();
                    string rawMac = baseMatch.Groups["mac"].Value.Trim();
                    string formattedMac = PortParser.FormatMacAddress(rawMac);

                    string rest = trimmed.Substring(baseMatch.Length).Trim();
                    var parts = rest.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);

                    string portName = string.Empty;

                    if (parts.Length == 1)
                    {
                        portName = parts[0];
                    }
                    else if (parts.Length >= 2)
                    {
                        string part1 = parts[0];
                        string part2 = parts[1];

                        if (KnownMacTypes.Contains(part2))
                        {
                            portName = part1;
                        }
                        else if (KnownMacTypes.Contains(part1))
                        {
                            portName = part2;
                        }
                        else if (IsLikelyPortName(part1))
                        {
                            portName = part1;
                        }
                        else
                        {
                            portName = part1;
                        }
                    }

                    if (!string.IsNullOrEmpty(portName))
                    {
                        macList.Add((
                            PortName: NormalizePortName(portName.Trim()),
                            MacAddress: formattedMac,
                            Vlan: vlan
                        ));
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to parse Dell MAC line '{line}': {ex.Message}");
            }
        }
        return macList;
    }

    private static bool IsLikelyPortName(string token)
    {
        if (string.IsNullOrEmpty(token))
            return false;

        string t = token.ToLowerInvariant();
        return t.StartsWith("gi") ||
               t.StartsWith("te") ||
               t.StartsWith("fa") ||
               t.StartsWith("po") ||
               t.StartsWith("eth") ||
               t.StartsWith("g") ||
               t.StartsWith("e") ||
               int.TryParse(t, out _);
    }

    public Dictionary<string, string> ParseVlanNames(string vlanOutput) => VlanTableParser.ParseDell(vlanOutput);

    public string NormalizePortName(string portName)
    {
        if (string.IsNullOrEmpty(portName))
            return string.Empty;

        string name = portName.Replace(" ", "").Trim();

        var match = DellPortNameRegex.Match(name);
        if (match.Success)
        {
            string type = match.Groups["type"].Value.ToLowerInvariant();
            string normType = type switch
            {
                "g" or "gi" => "Gi",
                "xg" or "te" => "Te",
                "e" or "fa" => "Fa",
                "eth" or "ethernet" => "Eth",
                "po" => "Po",
                _ => char.ToUpper(type[0]) + type.Substring(1)
            };

            string num = match.Groups["num"].Value;
            string suffix = match.Groups["suffix"].Value;

            if (match.Groups["unit"].Success && !string.IsNullOrEmpty(match.Groups["unit"].Value))
            {
                string unit = match.Groups["unit"].Value;
                // Reconstruct stack ports (e.g. 1/g5 -> Gi1/0/5) to match Cisco-like layout logic
                return $"{normType}{unit}/0/{num}{suffix}";
            }
            else
            {
                // If the port type is Gi/Te/Fa and has no stack suffix, expand it to Unit 1, Stack 0 (e.g. gi1 -> Gi1/0/1)
                if (normType != "Po" && string.IsNullOrEmpty(suffix))
                {
                    return $"{normType}1/0/{num}";
                }
                return $"{normType}{num}{suffix}";
            }
        }

        return name;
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

    private static bool IsSameMacAddress(string mac1, string mac2)
    {
        if (string.IsNullOrEmpty(mac1) || string.IsNullOrEmpty(mac2))
            return false;

        string clean1 = Regex.Replace(mac1, @"[^0-9a-fA-F]", "");
        string clean2 = Regex.Replace(mac2, @"[^0-9a-fA-F]", "");

        if (clean1.Length == 0 || clean2.Length == 0)
            return false;

        return clean1.Equals(clean2, StringComparison.OrdinalIgnoreCase);
    }

    // LLDP loopback detection — equivalent of ParseCdpLoopbackPorts for Dell
    public List<string> ParseCdpLoopbackPorts(string lldpOutput, string ownHostname, string ownMac = "")
    {
        var loopbackPorts = new List<string>();

        if (string.IsNullOrWhiteSpace(lldpOutput) || string.IsNullOrWhiteSpace(ownHostname))
            return loopbackPorts;

        // Split by LLDP neighbor blocks (separated by blank lines or dashes)
        var blocks = Regex.Split(lldpOutput, @"(?:\r?\n){2,}|-{5,}");

        foreach (var block in blocks)
        {
            var deviceIdMatch = LldpDeviceIdRegex.Match(block);
            var localPortMatch = LldpLocalPortRegex.Match(block);

            if (deviceIdMatch.Success && localPortMatch.Success)
            {
                string deviceId = deviceIdMatch.Groups[1].Value.Trim();
                string localPort = localPortMatch.Groups[1].Value.Trim();

                if (IsSameHostname(deviceId, ownHostname) || (!string.IsNullOrEmpty(ownMac) && IsSameMacAddress(deviceId, ownMac)))
                {
                    loopbackPorts.Add(NormalizePortName(localPort));
                }
            }
        }

        // Try summary format line-by-line parsing if no detail blocks matched
        if (loopbackPorts.Count == 0)
        {
            var lines = lldpOutput.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);

            foreach (var line in lines)
            {
                var trimmed = line.Trim();
                if (string.IsNullOrEmpty(trimmed) ||
                    trimmed.Contains("Capability", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.Contains("Device ID", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.Contains("Local Interface", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.Contains("Local Intrfce", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.Contains("System Name", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.Contains("Port ID", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var parts = trimmed.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length > 1)
                {
                    string localPort = parts[0];
                    bool isLoopback = false;

                    // Scan subsequent columns to see if any matches hostname or MAC address
                    for (int i = 1; i < parts.Length; i++)
                    {
                        string part = parts[i];
                        if (IsSameHostname(part, ownHostname) || (!string.IsNullOrEmpty(ownMac) && IsSameMacAddress(part, ownMac)))
                        {
                            isLoopback = true;
                            break;
                        }
                    }

                    if (isLoopback)
                    {
                        string normalized = NormalizePortName(localPort);
                        if (!loopbackPorts.Contains(normalized, StringComparer.OrdinalIgnoreCase))
                        {
                            loopbackPorts.Add(normalized);
                        }
                    }
                }
            }
        }

        return loopbackPorts;
    }

    private static string NormalizeStatus(string raw)
    {
        return raw.ToLowerInvariant() switch
        {
            "up" or "connected" => "connected",
            "down" or "notconnect" => "notconnect",
            "disabled" or "err-disabled" => "disabled",
            _ => raw.ToLower()
        };
    }
}
