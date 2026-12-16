using System.Collections.Generic;
using SwitchVisualMap.Models;

namespace SwitchVisualMap.Services;

public static class SwitchProfiles
{
    public static SwitchProfile Cisco { get; } = new SwitchProfile
    {
        VendorName = "Cisco",
        DisplayName = "Cisco Catalyst",
        DisablePagingCommand = "terminal length 0",
        ShowStatusCommand = "show interfaces status",
        ShowMacTableCommand = "show mac address-table",
        ShowMacTableFallbackCommand = "show mac-address-table",
        ShowVlanCommand = "show vlan brief",
        ShowInterfaceFormat = "show interfaces {0}",
        ShowPortMacFormat = "show mac address-table interface {0}",
        ShutdownCommands = new[] { "configure terminal", "interface {0}", "shutdown", "end" },
        NoShutdownCommands = new[] { "configure terminal", "interface {0}", "no shutdown", "end" },
        ShowNeighborCommand = "show cdp neighbors detail",
        ShowVersionCommand = "show version",
        EnableCommand = "enable",
        PromptTerminators = new[] { "#" },
        ExportCommands = new Dictionary<string, string>
        {
            { "System Version", "show version" },
            { "Running Configuration", "show running-config" },
            { "MAC Address Table", "show mac address-table" },
            { "ARP Table", "show arp" },
            { "CDP Neighbors Detail", "show cdp neighbors detail" },
            { "LLDP Neighbors Detail", "show lldp neighbors detail" },
            { "Detailed Interfaces Status", "show interfaces" },
            { "Summary Interfaces Status", "show interfaces status" },
            { "Interface Counters", "show interfaces counters" },
            { "VLAN Brief Info", "show vlan brief" },
            { "Spanning Tree Status", "show spanning-tree" },
            { "Port Security Status", "show port-security" },
            { "IP Access Lists", "show ip access-lists" },
            { "CPU Usage Processes", "show processes cpu" },
            { "Memory Usage Processes", "show processes memory" },
            { "System Logging Syslog", "show logging" },
            { "Environment Sensors Status", "show environment" },
            { "NTP Sync Status", "show ntp status" },
            { "System Clock Time", "show clock" },
            { "IP Interfaces Brief", "show ip interface brief" }
        }
    };

    public static SwitchProfile DellPowerConnect { get; } = new SwitchProfile
    {
        VendorName = "Dell",
        DisplayName = "Dell PowerConnect 5548",
        DisablePagingCommand = "terminal datadump",
        ShowStatusCommand = "show interfaces status",
        ShowMacTableCommand = "show mac address-table",
        ShowMacTableFallbackCommand = "show mac-address-table",
        ShowVlanCommand = "show vlan",
        ShowNeighborCommand = "show lldp neighbors",
        ShowVersionCommand = "show version",
        EnableCommand = "enable",
        PromptTerminators = new[] { "#", ">" },
        ExportCommands = new Dictionary<string, string>
        {
            { "System Version", "show version" },
            { "Running Configuration", "show running-config" },
            { "MAC Address Table", "show mac address-table" },
            { "ARP Table", "show arp" },
            { "CDP Neighbors Detail", "show lldp neighbors" },
            { "LLDP Neighbors Detail", "show lldp neighbors" },
            { "Detailed Interfaces Status", "show interfaces configuration" },
            { "Summary Interfaces Status", "show interfaces status" },
            { "Interface Counters", "show interfaces counters" },
            { "VLAN Brief Info", "show vlan" },
            { "Spanning Tree Status", "show spanning-tree" },
            { "Port Security Status", "show interfaces security" },
            { "IP Access Lists", "show ip access-list" },
            { "CPU Usage Processes", "show cpu utilization" },
            { "Memory Usage Processes", "show memory" },
            { "System Logging Syslog", "show logging" },
            { "Environment Sensors Status", "show system" },
            { "NTP Sync Status", "show sntp status" },
            { "System Clock Time", "show clock" },
            { "IP Interfaces Brief", "show ip interface" }
        }
    };

    public static List<SwitchProfile> All { get; } = new List<SwitchProfile>
    {
        Cisco,
        DellPowerConnect
    };
}
