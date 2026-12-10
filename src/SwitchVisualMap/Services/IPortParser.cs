using System.Collections.Generic;
using SwitchVisualMap.Models;

namespace SwitchVisualMap.Services;

public interface IPortParser
{
    List<PortInfo> ParseStatus(string showInterfacesStatusOutput);
    List<(string PortName, string MacAddress, string Vlan)> ParseMacAddresses(string macTableOutput);
    string NormalizePortName(string portName);
    List<string> ParseCdpLoopbackPorts(string cdpOutput, string ownHostname, string ownMac = "");
}
