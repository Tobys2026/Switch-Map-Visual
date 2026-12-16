using SwitchVisualMap.Services;

namespace SwitchVisualMap.Tests;

public class CiscoPortParserTests
{
    private readonly PortParser _parser = new();

    private const string StatusOutput =
        "Port      Name               Status       Vlan       Duplex  Speed Type\r\n" +
        "Gi1/0/1   Uplink to core     connected    trunk      a-full a-1000 10/100/1000BaseTX\r\n" +
        "Gi1/0/2                      notconnect   1          auto    auto  10/100/1000BaseTX\r\n" +
        "Gi1/0/3   printer            connected    20         a-full a-100  10/100/1000BaseTX\r\n" +
        "Gi1/0/4                      err-disabled 1          auto    auto  10/100/1000BaseTX\r\n";

    [Fact]
    public void StatusTable_IsParsed()
    {
        var ports = _parser.ParseStatus(StatusOutput);

        Assert.Equal(4, ports.Count);
        Assert.Equal("Uplink to core", ports[0].Description);
        Assert.Equal("trunk", ports[0].Vlan);
        Assert.Equal("", ports[1].Description);
        Assert.Equal("notconnect", ports[1].Status);
        Assert.Equal("20", ports[2].Vlan);
        Assert.Equal("err-disabled", ports[3].Status);
    }

    [Fact]
    public void HeaderAndPromptLines_AreIgnored()
    {
        var ports = _parser.ParseStatus("Switch#show interfaces status\r\n" + StatusOutput + "Switch#");
        Assert.Equal(4, ports.Count);
    }

    [Fact]
    public void MacTable_IsParsed()
    {
        var macs = _parser.ParseMacAddresses(
            "Vlan    Mac Address       Type        Ports\r\n" +
            "----    -----------       --------    -----\r\n" +
            "  20    0014.2201.2345    DYNAMIC     Gi1/0/3\r\n");

        var mac = Assert.Single(macs);
        Assert.Equal("Gi1/0/3", mac.PortName);
        Assert.Equal("00:14:22:01:23:45", mac.MacAddress);
        Assert.Equal("20", mac.Vlan);
    }

    [Theory]
    [InlineData("0014.2201.2345", "00:14:22:01:23:45")]
    [InlineData("00-14-22-01-23-45", "00:14:22:01:23:45")]
    [InlineData("001422012345", "00:14:22:01:23:45")]
    public void MacFormatting(string raw, string expected) =>
        Assert.Equal(expected, PortParser.FormatMacAddress(raw));

    [Theory]
    [InlineData("GigabitEthernet1/0/5", "Gi1/0/5")]
    [InlineData("FastEthernet0/1", "Fa0/1")]
    [InlineData("TenGigabitEthernet1/1/1", "Te1/1/1")]
    [InlineData("Port-channel2", "Po2")]
    [InlineData("gi1/0/5", "Gi1/0/5")]
    public void PortNames_AreNormalised(string raw, string expected) =>
        Assert.Equal(expected, _parser.NormalizePortName(raw));

    [Fact]
    public void CdpLoopback_IsDetectedByOwnHostname()
    {
        string cdp =
            "-------------------------\r\nDevice ID: MySwitch.example.com\r\nInterface: GigabitEthernet1/0/9,  Port ID (outgoing port): GigabitEthernet1/0/10\r\n" +
            "-------------------------\r\nDevice ID: Core1\r\nInterface: GigabitEthernet1/0/1,  Port ID (outgoing port): Gi0/1\r\n";

        var loops = _parser.ParseCdpLoopbackPorts(cdp, "MySwitch");

        Assert.Equal(new[] { "Gi1/0/9" }, loops);
    }
}
