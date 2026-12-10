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
    public string ShowNeighborCommand { get; set; } = string.Empty;
    public string ShowVersionCommand { get; set; } = "show version";
    public string EnableCommand { get; set; } = "enable";
    public string[] PromptTerminators { get; set; } = { "#" };
    public Dictionary<string, string> ExportCommands { get; set; } = new();
}
