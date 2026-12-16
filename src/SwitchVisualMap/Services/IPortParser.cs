using System.Collections.Generic;
using SwitchVisualMap.Models;

namespace SwitchVisualMap.Services;

public interface IPortParser
{
    List<PortInfo> ParseStatus(string showInterfacesStatusOutput);
    List<(string PortName, string MacAddress, string Vlan)> ParseMacAddresses(string macTableOutput);
    string NormalizePortName(string portName);

    /// <summary>VLAN id to name, from the output of the profile's VLAN command.</summary>
    Dictionary<string, string> ParseVlanNames(string vlanOutput);
    List<string> ParseCdpLoopbackPorts(string cdpOutput, string ownHostname, string ownMac = "");
}
