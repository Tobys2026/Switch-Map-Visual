using SwitchVisualMap.Services;
using SwitchVisualMap.ViewModels;

namespace SwitchVisualMap.Tests;

public class VlanParserTests
{
    [Fact]
    public void CiscoShowVlanBrief_YieldsIdsAndNames()
    {
        const string output =
            "VLAN Name                             Status    Ports\r\n" +
            "---- -------------------------------- --------- -------------------------------\r\n" +
            "1    default                          active    Gi1/0/2, Gi1/0/4\r\n" +
            "                                                Gi1/0/6, Gi1/0/8\r\n" +
            "20   printers                         active    Gi1/0/5\r\n" +
            "1002 fddi-default                     act/unsup\r\n";

        var names = new PortParser().ParseVlanNames(output);

        Assert.Equal("default", names["1"]);
        Assert.Equal("printers", names["20"]);
        Assert.Equal("fddi-default", names["1002"]);
        Assert.Equal(3, names.Count);                       // port continuation lines are not VLANs
    }

    [Fact]
    public void DellShowVlan_ParsesIdAndName_AndIgnoresNameThatRepeatsTheId()
    {
        // Layout assumed from Dell documentation; not captured from hardware.
        const string output =
            "Vlan       Name                   Tagged Ports      UnTagged Ports      Created by\r\n" +
            "---- ----------------- --------------------- --------------------- ----------------\r\n" +
            "  1            1                                gi1/0/1-48              Default\r\n" +
            " 20      printers        gi1/0/48              gi1/0/5                 Static\r\n";

        var names = new DellPortParser().ParseVlanNames(output);

        Assert.Equal("", names["1"]);
        Assert.Equal("printers", names["20"]);
    }

    [Fact]
    public void ErrorOutput_YieldsNothing()
    {
        Assert.Empty(new PortParser().ParseVlanNames("% Invalid input detected at '^' marker."));
    }
}

public class VlanViewModelTests
{
    private static async Task<(MainViewModel Vm, FakeSwitchConnection Fake)> ConnectedAsync()
    {
        var fake = new FakeSwitchConnection();
        fake.Responses["show version"] = "Base ethernet MAC Address       : 00:11:22:33:44:55";
        fake.Responses["show interfaces status"] =
            "Port      Name               Status       Vlan       Duplex  Speed Type\r\n" +
            "Gi1/0/1   uplink             connected    trunk      a-full a-1000 10/100/1000BaseTX\r\n" +
            "Gi1/0/2                      notconnect   1          auto    auto  10/100/1000BaseTX\r\n" +
            "Gi1/0/3   printer            connected    20         a-full a-100  10/100/1000BaseTX\r\n";
        fake.Responses["show vlan brief"] =
            "1    default                          active    Gi1/0/2\r\n" +
            "20   printers                         active    Gi1/0/3\r\n";
        fake.Responses["show mac address-table"] = "";
        fake.Responses["show cdp neighbors detail"] = "";

        var vm = new MainViewModel(null, fake) { AutoConnect = false };
        vm.SelectProfileCommand.Execute(SwitchProfiles.Cisco);
        vm.ConnectCommand.Execute(null);
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!(vm.Ports.Count == 3 && !vm.IsLoading))
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException();
            await Task.Delay(10);
        }
        return (vm, fake);
    }

    [Fact]
    public async Task PortsGetTheirVlanNames_AndTheVlanListIsBuilt()
    {
        var (vm, _) = await ConnectedAsync();
        using var _ = vm;

        Assert.Equal("printers", vm.Ports.Single(p => p.PortName == "Gi1/0/3").VlanName);
        Assert.Equal("20 printers", vm.Ports.Single(p => p.PortName == "Gi1/0/3").VlanLabel);
        Assert.Equal("", vm.Ports.Single(p => p.PortName == "Gi1/0/1").VlanName);      // trunk

        Assert.Equal(new[] { "1", "20" }, vm.Vlans.Select(v => v.Id));
        Assert.Equal(1, vm.Vlans.Single(v => v.Id == "20").PortCount);
    }

    [Fact]
    public async Task FilterMatchesVlanName_AndPickingAVlanFiltersTheTable()
    {
        var (vm, _) = await ConnectedAsync();
        using var _ = vm;

        vm.PortFilterText = "print";
        Assert.Equal(new[] { "Gi1/0/3" }, vm.FilteredPorts.Select(p => p.PortName));

        vm.PortFilterText = "";
        vm.SelectedVlan = vm.Vlans.Single(v => v.Id == "1");
        Assert.Equal(new[] { "Gi1/0/2" }, vm.FilteredPorts.Select(p => p.PortName));

        vm.ClearVlanFilterCommand.Execute(null);
        Assert.Equal(3, vm.FilteredPorts.Count);
    }

    [Fact]
    public async Task VlanNamesAreNotRefetchedOnEveryBackgroundPoll()
    {
        var (vm, fake) = await ConnectedAsync();
        using var _ = vm;
        Assert.Equal(1, fake.Count("show vlan brief"));

        vm.RefreshCommand.Execute(null);                    // manual refresh re-reads them
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (fake.Count("show vlan brief") < 2 && DateTime.UtcNow < deadline) await Task.Delay(10);
        Assert.Equal(2, fake.Count("show vlan brief"));
    }
}

public class DemoTerminalTests
{
    private static MainViewModel Demo()
    {
        var vm = new MainViewModel(null, new DemoSwitchConnection()) { AutoConnect = false };
        vm.SelectProfileCommand.Execute(SwitchProfiles.Cisco);
        vm.ConnectCommand.Execute(null);
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!(vm.Ports.Count == 28 && !vm.IsLoading))
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException();
            Thread.Sleep(10);
        }
        return vm;
    }

    [Fact]
    public void TypedCommandsAreEchoedAndAnswered()
    {
        using var vm = Demo();
        Assert.True(vm.IsAtCleanPrompt);

        vm.SendTerminalInput("show vlan brief\r");

        string screen = vm.Terminal.GetAllText();
        Assert.Contains("DemoSwitch#show vlan brief", screen);
        Assert.Contains("CORP-DATA", screen);
        Assert.True(vm.IsAtCleanPrompt);
    }

    [Fact]
    public void BackspaceAndHistoryRedrawWork()
    {
        using var vm = Demo();

        vm.SendTerminalInput("show versionX\b\r");
        Assert.Contains("Base ethernet MAC Address", vm.Terminal.GetAllText());

        vm.SendTerminalInput("\x1b[A");                       // up arrow recalls the last command
        Assert.Equal("DemoSwitch#show version", vm.Terminal.CurrentLineText());
    }

    [Fact]
    public void ConfigModeIsNotACleanPrompt_AndShutdownReachesThePortMap()
    {
        using var vm = Demo();

        vm.SendTerminalInput("configure terminal\r");
        Assert.False(vm.IsAtCleanPrompt);                     // polling must stay away from config mode

        vm.SendTerminalInput("interface Gi1/0/3\rshutdown\rend\r");
        Assert.True(vm.IsAtCleanPrompt);

        // The post-command refresh runs once the console is idle at a clean prompt
        var deadline = DateTime.UtcNow.AddSeconds(15);
        var port = vm.Ports.Single(p => p.PortName == "Gi1/0/3");
        while (port.Status != "disabled" && DateTime.UtcNow < deadline) Thread.Sleep(100);
        Assert.Equal("disabled", port.Status);
    }

    [Fact]
    public void HalfTypedLineIsNotACleanPrompt()
    {
        using var vm = Demo();
        vm.SendTerminalInput("show ver");
        Assert.False(vm.IsAtCleanPrompt);
    }
}
