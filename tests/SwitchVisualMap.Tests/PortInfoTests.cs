using SwitchVisualMap.Models;

namespace SwitchVisualMap.Tests;

public class PortInfoTests
{
    [Theory]
    [InlineData("connected", "connected")]
    [InlineData("notconnect", "notconnect")]
    [InlineData("disabled", "disabled")]
    [InlineData("err-disabled", "errdisabled")]
    [InlineData("something-new", "unknown")]
    public void VisualState_FollowsStatus(string status, string expected) =>
        Assert.Equal(expected, new PortInfo { Status = status }.VisualState);

    [Fact]
    public void LearnedMac_BeatsStatus_AndLoopbackBeatsEverything()
    {
        var port = new PortInfo { Status = "notconnect" };
        port.MacAddresses = new List<string> { "00:11:22:33:44:55" };
        Assert.Equal("active", port.VisualState);

        port.IsLoopback = true;
        Assert.Equal("loopback", port.VisualState);
        Assert.Equal("LOOPBACK", port.StatusDisplay);
    }

    [Fact]
    public void ChangingInputs_RaisesVisualStateChanged()
    {
        var port = new PortInfo { Status = "notconnect" };
        var changed = new List<string?>();
        port.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        port.Status = "connected";
        port.MacAddresses = new List<string> { "aa" };
        port.IsLoopback = true;

        Assert.Equal(3, changed.Count(n => n == nameof(PortInfo.VisualState)));
    }
}
