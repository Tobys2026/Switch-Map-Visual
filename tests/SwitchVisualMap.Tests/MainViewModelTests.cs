using SwitchVisualMap.Services;
using SwitchVisualMap.ViewModels;

namespace SwitchVisualMap.Tests;

public class MainViewModelTests
{
    private const string StatusOutput =
        "Port      Name               Status       Vlan       Duplex  Speed Type\r\n" +
        "Gi1/0/1   uplink             connected    trunk      a-full a-1000 10/100/1000BaseTX\r\n" +
        "Gi1/0/2                      notconnect   1          auto    auto  10/100/1000BaseTX\r\n" +
        "Gi1/0/3   printer            connected    20         a-full a-100  10/100/1000BaseTX\r\n";

    private static FakeSwitchConnection NewSwitch()
    {
        var fake = new FakeSwitchConnection();
        fake.Responses["show version"] = "Base ethernet MAC Address       : 00:11:22:33:44:55";
        fake.Responses["show interfaces status"] = StatusOutput;
        fake.Responses["show mac address-table"] = "  20    0014.2201.2345    DYNAMIC     Gi1/0/3";
        fake.Responses["show cdp neighbors detail"] = "";
        return fake;
    }

    /// <summary>Drives the view model through profile selection and connect, and waits for the first port map.</summary>
    private static async Task<MainViewModel> ConnectedAsync(FakeSwitchConnection fake)
    {
        var vm = new MainViewModel(null, fake) { AutoConnect = false };
        vm.SelectProfileCommand.Execute(SwitchProfiles.Cisco);
        vm.ConnectCommand.Execute(null);

        await WaitUntilAsync(() => vm.Ports.Count == 3 && !vm.IsLoading);
        return vm;
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 5000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException("Condition not met in time");
            await Task.Delay(10);
        }
    }

    [Fact]
    public async Task Connect_BuildsThePortMapFromTheSwitchOutput()
    {
        using var vm = await ConnectedAsync(NewSwitch());

        Assert.True(vm.IsConnected);
        Assert.Equal(3, vm.Ports.Count);
        var printer = vm.Ports.Single(p => p.PortName == "Gi1/0/3");
        Assert.Equal("20", printer.Vlan);
        Assert.Equal(new[] { "00:14:22:01:23:45" }, printer.MacAddresses);
        Assert.Equal("active", printer.VisualState);
    }

    [Fact]
    public async Task PagingIsDisabledOncePerSession_NotOnEveryPoll()
    {
        var fake = NewSwitch();
        using var vm = await ConnectedAsync(fake);

        vm.RefreshCommand.Execute(null);
        await WaitUntilAsync(() => fake.Count("show interfaces status") >= 2 && !vm.IsLoading);
        vm.RefreshCommand.Execute(null);
        await WaitUntilAsync(() => fake.Count("show interfaces status") >= 3 && !vm.IsLoading);

        Assert.Equal(1, fake.Count("terminal length 0"));
    }

    [Fact]
    public async Task ConcurrentRefreshes_AreCoalescedInsteadOfOverlapping()
    {
        var fake = NewSwitch();
        using var vm = await ConnectedAsync(fake);
        int before = fake.Count("show interfaces status");

        fake.CommandDelay = TimeSpan.FromMilliseconds(40);
        for (int i = 0; i < 5; i++)
            vm.RefreshCommand.Execute(null);

        await WaitUntilAsync(() => fake.Count("show interfaces status") > before && !vm.IsLoading);
        await Task.Delay(300); // let any (incorrectly) queued extra runs show up

        // One run in flight + exactly one follow-up for everything that arrived meanwhile
        Assert.Equal(2, fake.Count("show interfaces status") - before);
    }

    [Fact]
    public async Task FailingNeighborCommand_IsNotRetriedOnEveryPoll()
    {
        var fake = NewSwitch();
        fake.Responses["show cdp neighbors detail"] = "% CDP is not enabled";
        fake.Responses["show cdp neighbors"] = "% CDP is not enabled";
        fake.Responses["show lldp neighbors detail"] = "% Invalid input detected at '^' marker.";
        fake.Responses["show lldp neighbors"] = "Device ID  Local Intf  Hold-time\r\nCore1  Gi1/0/1  120";
        using var vm = await ConnectedAsync(fake);

        vm.RefreshCommand.Execute(null);
        await WaitUntilAsync(() => fake.Count("show interfaces status") >= 2 && !vm.IsLoading);

        Assert.Equal(1, fake.Count("show cdp neighbors detail"));
        Assert.Equal(2, fake.Count("show lldp neighbors"));
    }

    [Fact]
    public async Task LinkDownSyslog_UpdatesThePortImmediately()
    {
        var fake = NewSwitch();
        using var vm = await ConnectedAsync(fake);
        var port = vm.Ports.Single(p => p.PortName == "Gi1/0/3");
        Assert.Equal("connected", port.Status);

        fake.Receive("\r\n%LINK-3-UPDOWN: Interface GigabitEthernet1/0/3, changed state to down\r\n");

        Assert.Equal("notconnect", port.Status);
        Assert.Empty(port.MacAddresses);
    }

    [Fact]
    public async Task LinkEventSplitAcrossReads_StillUpdatesThePort()
    {
        var fake = NewSwitch();
        using var vm = await ConnectedAsync(fake);
        var port = vm.Ports.Single(p => p.PortName == "Gi1/0/3");

        fake.Receive("\r\n%LINK-3-UPDOWN: Interface Gigabit");
        fake.Receive("Ethernet1/0/3, changed state to down\r\n");

        Assert.Equal("notconnect", port.Status);
    }

    [Fact]
    public async Task UnpluggedConsole_IsReportedAndPollingStops()
    {
        var fake = NewSwitch();
        using var vm = await ConnectedAsync(fake);

        fake.Connected = false;
        vm.RefreshCommand.Execute(null);
        await WaitUntilAsync(() => !vm.IsConnected);

        Assert.Contains("disconnected", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
        Assert.False(vm.AnyPortConnected);
    }

    [Fact]
    public void CredentialPrompt_ReflectsLoginState()
    {
        using var vm = new MainViewModel(null, NewSwitch());
        Assert.False(vm.IsCredentialPromptVisible);

        vm.IsLoginRequired = true;
        Assert.True(vm.IsCredentialPromptVisible);
        Assert.Equal("Username:", vm.CredentialPromptLabel);

        vm.IsLoginRequired = false;
        vm.IsPasswordRequired = true;
        Assert.Equal("Password:", vm.CredentialPromptLabel);
    }

    [Fact]
    public async Task Table_FilterByMacIgnoresSeparatorStyle()
    {
        using var vm = await ConnectedAsync(NewSwitch());

        vm.PortFilterText = "0014.2201";
        Assert.Equal(new[] { "Gi1/0/3" }, vm.FilteredPorts.Select(p => p.PortName));

        vm.PortFilterText = "14:22:01:23";
        Assert.Equal(new[] { "Gi1/0/3" }, vm.FilteredPorts.Select(p => p.PortName));
    }

    [Fact]
    public async Task Table_StateFilterAndSortWork()
    {
        using var vm = await ConnectedAsync(NewSwitch());

        vm.PortFilterMode = "Down";
        Assert.Equal(new[] { "Gi1/0/2" }, vm.FilteredPorts.Select(p => p.PortName));

        vm.PortFilterMode = "All";
        vm.SortCommand.Execute("vlan");
        Assert.Equal(new[] { "Gi1/0/2", "Gi1/0/3", "Gi1/0/1" }, vm.FilteredPorts.Select(p => p.PortName));
        vm.SortCommand.Execute("vlan");
        Assert.Equal("Gi1/0/1", vm.FilteredPorts.First().PortName); // trunk sorts last ascending, first descending
    }

    [Fact]
    public async Task Summary_CountsPortsByState()
    {
        using var vm = await ConnectedAsync(NewSwitch());

        Assert.Equal("3 ports   2 up   1 down", vm.PortCountsText);
        Assert.False(vm.HasFaults);
    }

    [Fact]
    public async Task LinkDown_IsRecordedInTheEventsLog()
    {
        var fake = NewSwitch();
        using var vm = await ConnectedAsync(fake);

        fake.Receive("\r\n%LINK-3-UPDOWN: Interface GigabitEthernet1/0/3, changed state to down\r\n");
        await WaitUntilAsync(() => vm.Events.Any(e => e.Text.Contains("Gi1/0/3 link down")));

        Assert.Equal(Models.EventSeverity.Warning, vm.Events.First(e => e.Text.Contains("link down")).Severity);
    }
}
