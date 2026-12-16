using System.Collections.Generic;

namespace SwitchVisualMap.Models;

public class SwitchProfile
{
    public string VendorName { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string DisablePagingCommand { get; set; } = "terminal length 0";
    public string ShowStatusCommand { get; set; } = "show interfaces status";
    public string ShowMacTableCommand { get; set; } = "show mac address-table";
    public string ShowMacTableFallbackCommand { get; set; } = "show mac-address-table";
    public string ShowVlanCommand { get; set; } = "show vlan brief";
    // Per-port actions. {0} is the interface name. Empty means the button is not offered for this platform.
    public string ShowInterfaceFormat { get; set; } = string.Empty;
    public string ShowPortMacFormat { get; set; } = string.Empty;
    public string[] ShutdownCommands { get; set; } = System.Array.Empty<string>();
    public string[] NoShutdownCommands { get; set; } = System.Array.Empty<string>();
    public string ShowNeighborCommand { get; set; } = string.Empty;
    public string ShowVersionCommand { get; set; } = "show version";
    public string EnableCommand { get; set; } = "enable";
    public string[] PromptTerminators { get; set; } = { "#" };
    public Dictionary<string, string> ExportCommands { get; set; } = new();
}
