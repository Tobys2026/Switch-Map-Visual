namespace SwitchVisualMap.Models;

/// <summary>One row of the VLANs tab: id, name from the switch, and how many access ports use it.</summary>
public sealed record VlanInfo(string Id, string Name, int PortCount, string Members = "")
{
    public string NameDisplay => Name;
    public string FilterLabel => string.IsNullOrEmpty(Name) ? $"VLAN {Id} (clear)" : $"VLAN {Id} {Name} (clear)";
    public string PortCountText => PortCount == 0 ? "" : PortCount.ToString();
}
