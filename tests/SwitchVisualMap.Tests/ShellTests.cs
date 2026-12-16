using SwitchVisualMap.Models;
using SwitchVisualMap.Services;
using SwitchVisualMap.ViewModels;

namespace SwitchVisualMap.Tests;

public class FaceplateBuilderTests
{
    private static List<PortInfo> Ports(params string[] names) =>
        names.Select(n => new PortInfo { PortName = n, Status = "notconnect" }).ToList();

    [Fact]
    public void CopperPortsPairIntoColumns_InBlocksOfSix_AndModulePortsAreUplinks()
    {
        var names = Enumerable.Range(1, 24).Select(i => $"Gi1/0/{i}")
            .Concat(Enumerable.Range(1, 4).Select(i => $"Gi1/1/{i}")).ToArray();

        var unit = Assert.Single(FaceplateBuilder.Build(Ports(names)));

        Assert.Equal(2, unit.Groups.Count);
        Assert.Equal(6, unit.Groups[0].Columns.Count);
        Assert.Equal(new[] { "Gi1/0/1", "Gi1/0/2" }, unit.Groups[0].Columns[0].Ports.Select(p => p.PortName));
        Assert.Equal(new[] { "S1", "S2", "S3", "S4" }, unit.Uplinks.SelectMany(c => c.Ports).Select(p => p.FaceLabel));
        Assert.All(unit.Uplinks.SelectMany(c => c.Ports), p => Assert.True(p.IsSfp));
    }

    [Fact]
    public void OnAFastEthernetSwitchTheGigabitPortsAreUplinks()
    {
        var ports = Ports("Fa0/1", "Fa0/2", "Gi0/1", "Gi0/2");

        var unit = Assert.Single(FaceplateBuilder.Build(ports));

        Assert.Equal(new[] { "Gi0/1", "Gi0/2" }, unit.Uplinks.SelectMany(c => c.Ports).Select(p => p.PortName));
    }

    [Fact]
    public void EachStackMemberGetsItsOwnPanel()
    {
        var units = FaceplateBuilder.Build(Ports("Gi1/0/1", "Gi2/0/1", "Gi2/0/2"));

        Assert.Equal(new[] { "Switch 1", "Switch 2" }, units.Select(u => u.Label));
    }
}

public class ShellTests
{
    private static void WaitFor(Func<bool> condition, int seconds = 15)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException();
            Thread.Sleep(20);
        }
    }

    private static MainViewModel Demo()
    {
        var vm = new MainViewModel(null, new DemoSwitchConnection()) { AutoConnect = false };
        vm.SelectProfileCommand.Execute(SwitchProfiles.Cisco);
        vm.ConnectCommand.Execute(null);
        WaitFor(() => vm.Ports.Count == 28 && !vm.IsLoading);
        return vm;
    }

    private static PortInfo Port(MainViewModel vm, string name) => vm.Ports.Single(p => p.PortName == name);

    [Fact]
    public void DemoSwitchShowsEveryKindOfPortState()
    {
        using var vm = Demo();

        Assert.Equal("up", Port(vm, "Gi1/0/1").StateText);
        Assert.Equal("admin down", Port(vm, "Gi1/0/10").StateText);
        Assert.Equal("loopback", Port(vm, "Gi1/0/12").StateText);
        Assert.Equal("err-disabled", Port(vm, "Gi1/0/13").StateText);
        Assert.Equal(214, Port(vm, "Gi1/0/1").MacAddresses.Count);
        Assert.Equal("TO-DIST-02 Te1/1/1", Port(vm, "Gi1/1/1").Description);
        Assert.Equal("WS-C2960X-24TS-L", vm.ModelName);
    }

    [Fact]
    public void ShutdownAsksFirst_AndCancelSendsNothing()
    {
        using var vm = Demo();
        vm.SelectedPort = Port(vm, "Gi1/0/5");

        vm.ToggleShutdownCommand.Execute(null);

        Assert.True(vm.IsConfirmVisible);
        Assert.Equal("configure terminal\ninterface Gi1/0/5\nshutdown\nend", vm.ConfirmCommands);
        vm.CancelConfirmCommand.Execute(null);
        Assert.False(vm.IsConfirmVisible);
        Assert.DoesNotContain("configure terminal", vm.Terminal.GetAllText());
    }

    [Fact]
    public void ConfirmedShutdownRunsInTheTerminal_AndTheMapFollows()
    {
        using var vm = Demo();
        vm.SelectedPort = Port(vm, "Gi1/0/5");

        vm.ToggleShutdownCommand.Execute(null);
        vm.ConfirmCommand.Execute(null);

        WaitFor(() => Port(vm, "Gi1/0/5").IsAdminDown);
        Assert.Contains("interface Gi1/0/5", vm.Terminal.GetAllText());
        Assert.True(vm.IsAtCleanPrompt);
        Assert.Equal("No shutdown", vm.ShutdownButtonText);
    }

    [Fact]
    public async Task NothingIsSentWhileTheUserIsInConfigMode()
    {
        using var vm = Demo();
        vm.SendTerminalInput("configure terminal\r");

        Assert.False(await vm.RunInTerminalAsync(new[] { "show version" }));
        Assert.DoesNotContain("show version", vm.Terminal.GetAllText());
    }

    [Fact]
    public async Task ARejectedCommandStopsTheSequenceAndLeavesConfigMode()
    {
        using var vm = Demo();

        bool ok = await vm.RunInTerminalAsync(new[] { "configure terminal", "interface Gi9/9/9", "shutdown", "end" });

        Assert.False(ok);
        Assert.True(vm.IsAtCleanPrompt);
        Assert.Contains("rejected: shutdown", vm.StatusMessage);
    }

    [Fact]
    public void ClearingTheTerminalKeepsThePrompt()
    {
        using var vm = Demo();

        vm.ClearConsoleCommand.Execute(null);

        Assert.True(vm.IsAtCleanPrompt);
    }

    [Fact]
    public void DisconnectStopsAndButtonsSwitchBack()
    {
        using var vm = Demo();

        vm.ToggleConnectionCommand.Execute(null);

        Assert.False(vm.IsConnected);
        Assert.Equal("Connect", vm.ConnectButtonText);
        Assert.Equal("Not connected", vm.ConnectionState);
    }

    [Fact]
    public void PickingAVlanShowsItsPortsOnThePortsPage()
    {
        using var vm = Demo();
        vm.CurrentPage = "VLANs";

        vm.SelectedVlan = vm.Vlans.Single(v => v.Id == "101");

        Assert.True(vm.IsPortsPage);
        Assert.Equal(new[] { "Gi1/0/5", "Gi1/0/19", "Gi1/0/23" }, vm.FilteredPorts.Select(p => p.PortName));
        Assert.Equal("5, 19, 23", vm.SelectedVlan!.Members);
    }
}
