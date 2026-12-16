using SwitchVisualMap.Services;

namespace SwitchVisualMap.Tests;

public class DellPortParserTests
{
    private readonly DellPortParser _parser = new();

    [Fact]
    public void NineColumnFormat_IsParsed()
    {
        var ports = _parser.ParseStatus(
            "gi1/0/1  1G-Copper      --      --     --     --  Down           --     --\r\n" +
            "gi1/0/2  1G-Copper     Full   1000   Enabled  Off  Up             Off    Auto\r\n");

        Assert.Equal(2, ports.Count);
        Assert.Equal("Gi1/0/1", ports[0].PortName);
        Assert.Equal("notconnect", ports[0].Status);
        Assert.Equal("connected", ports[1].Status);
        Assert.Equal("1000", ports[1].Speed);
    }

    [Fact]
    public void Vlan_IsNotInventedWhenTheOutputHasNoVlanColumn()
    {
        var ports = _parser.ParseStatus("gi1/0/1  1G-Copper      --      --     --     --  Down           --     --");

        // Regression: this used to be hard-coded to "1", which is wrong for any port outside the default VLAN.
        Assert.Equal(DellPortParser.UnknownVlan, Assert.Single(ports).Vlan);
    }

    [Fact]
    public void SevenColumnFormat_KeepsDescription()
    {
        var ports = _parser.ParseStatus("gi1/0/3   Uplink to Core     Full   1000  Auto  Up         Off");

        var port = Assert.Single(ports);
        Assert.Equal("Uplink to Core", port.Description);
        Assert.Equal(DellPortParser.UnknownVlan, port.Vlan);
    }

    [Fact]
    public void TwoWordDescription_IsNotMistakenForTheNineColumnFormat()
    {
        // 9 whitespace-separated words, but it is the 7-column layout with a two-word description.
        var port = Assert.Single(_parser.ParseStatus("gi1/0/3   Uplink to Core     Full   1000  Auto  Up         Off"));

        Assert.Equal("Uplink to Core", port.Description);
        Assert.Equal("connected", port.Status);
        Assert.Equal("1000", port.Speed);
    }

    [Fact]
    public void CiscoLikeFormat_KeepsItsVlan()
    {
        var ports = _parser.ParseStatus("gi1    myport    connected    20    a-full  a-1000   1000BaseSX");

        var port = Assert.Single(ports);
        Assert.Equal("20", port.Vlan);
        Assert.Equal("connected", port.Status);
    }

    [Theory]
    [InlineData("gi1", "Gi1/0/1")]
    [InlineData("gi1/0/5", "Gi1/0/5")]
    [InlineData("1/g5", "Gi1/0/5")]
    [InlineData("te1/0/2", "Te1/0/2")]
    [InlineData("po3", "Po3")]
    public void PortNames_AreNormalised(string raw, string expected) =>
        Assert.Equal(expected, _parser.NormalizePortName(raw));

    [Fact]
    public void RealCapture_ParsesTheCleanLines()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "fixtures", "dell_show_interfaces_status.txt");
        var ports = _parser.ParseStatus(File.ReadAllText(path));

        Assert.True(ports.Count >= 19, $"expected at least 19 ports, got {ports.Count}");
        Assert.Equal("Gi1/0/1", ports[0].PortName);
        Assert.Equal("notconnect", ports[0].Status);

        // gi1/0/38 is the only live port in this capture
        var live = Assert.Single(ports, p => p.Status == "connected");
        Assert.Equal("Gi1/0/38", live.PortName);
        Assert.Equal("100", live.Speed);
    }

    [Fact]
    public void MacTable_IsParsedAndNormalised()
    {
        var macs = _parser.ParseMacAddresses("1   00:11:22:33:44:55   gi1/0/4   dynamic");

        var mac = Assert.Single(macs);
        Assert.Equal("Gi1/0/4", mac.PortName);
        Assert.Equal("00:11:22:33:44:55", mac.MacAddress);
        Assert.Equal("1", mac.Vlan);
    }

    [Fact]
    public void LldpLoopback_IsDetectedByOwnHostname()
    {
        string lldp =
            "Device ID: MySwitch\r\nLocal Interface: gi1/0/9\r\n\r\n" +
            "Device ID: OtherSwitch\r\nLocal Interface: gi1/0/10\r\n";

        var loops = _parser.ParseCdpLoopbackPorts(lldp, "MySwitch");

        Assert.Equal(new[] { "Gi1/0/9" }, loops);
    }
}
