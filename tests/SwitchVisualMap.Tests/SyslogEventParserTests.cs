using SwitchVisualMap.Services;

namespace SwitchVisualMap.Tests;

public class SyslogEventParserTests
{
    [Fact]
    public void CiscoLinkDown_IsParsed()
    {
        var parser = new SyslogEventParser();
        var events = parser.Feed("\r\n%LINK-3-UPDOWN: Interface GigabitEthernet1/0/5, changed state to down\r\n", out bool activity);

        Assert.True(activity);
        var e = Assert.Single(events);
        Assert.Equal(SyslogEventKind.LinkDown, e.Kind);
        Assert.Equal("GigabitEthernet1/0/5", e.Port);
    }

    [Fact]
    public void LineSplitAcrossChunks_IsStillParsed()
    {
        // The regression behind this class: serial reads can cut a syslog line anywhere.
        var parser = new SyslogEventParser();

        Assert.Empty(parser.Feed("\r\n%LINK-3-UPDOWN: Interface Gigabit", out bool a1));
        Assert.False(a1);
        Assert.Empty(parser.Feed("Ethernet1/0/5, changed sta", out _));
        var events = parser.Feed("te to up\r\n", out bool a3);

        Assert.True(a3);
        var e = Assert.Single(events);
        Assert.Equal(SyslogEventKind.LinkUp, e.Kind);
        Assert.Equal("GigabitEthernet1/0/5", e.Port);
    }

    [Fact]
    public void IncompleteLine_IsHeldBackUntilTerminated()
    {
        var parser = new SyslogEventParser();
        Assert.Empty(parser.Feed("%LINK-3-UPDOWN: Interface Fa0/1, changed state to up", out _));
        Assert.Single(parser.Feed("\r\n", out _));
    }

    [Theory]
    [InlineData("%LINK-W-Down:  gi1/0/7\r\n", SyslogEventKind.LinkDown, "gi1/0/7")]
    [InlineData("%LINK-I-Up:  gi1/0/7\r\n", SyslogEventKind.LinkUp, "gi1/0/7")]
    public void DellLinkMessages_AreParsed(string line, SyslogEventKind kind, string port)
    {
        var events = new SyslogEventParser().Feed(line, out bool activity);

        Assert.True(activity);
        var e = Assert.Single(events);
        Assert.Equal(kind, e.Kind);
        Assert.Equal(port, e.Port);
    }

    [Fact]
    public void LineProtoMessage_FlagsActivityWithoutAnEvent()
    {
        var events = new SyslogEventParser().Feed(
            "%LINEPROTO-5-UPDOWN: Line protocol on Interface GigabitEthernet1/0/5, changed state to up\r\n",
            out bool activity);

        Assert.True(activity);
        Assert.Empty(events);
    }

    [Fact]
    public void LoopbackDetectedAndCleared()
    {
        var parser = new SyslogEventParser();

        var detected = parser.Feed("%PM-4-ERR_DISABLE: loopback error detected on Gi1/0/9, putting Gi1/0/9 in err-disable state\r\n", out _);
        Assert.Contains(detected, e => e.Kind == SyslogEventKind.LoopbackDetected && e.Port.StartsWith("Gi1/0/9"));

        var cleared = parser.Feed("%PM-4-ERR_RECOVER: loopback cleared on Gi1/0/9\r\n", out _);
        Assert.Contains(cleared, e => e.Kind == SyslogEventKind.LoopbackCleared && e.Port.StartsWith("Gi1/0/9"));
    }

    [Fact]
    public void OrdinaryOutput_ProducesNothing()
    {
        var events = new SyslogEventParser().Feed("Switch#show version\r\nCisco IOS Software\r\n", out bool activity);
        Assert.Empty(events);
        Assert.False(activity);
    }

    [Fact]
    public void RunawayLineWithoutTerminator_DoesNotGrowForever()
    {
        var parser = new SyslogEventParser();
        for (int i = 0; i < 100; i++)
            parser.Feed(new string('x', 500), out _);

        // After the cap the buffer was dropped, so a fresh complete line still parses cleanly
        var events = parser.Feed("\r\n%LINK-3-UPDOWN: Interface Fa0/2, changed state to down\r\n", out _);
        Assert.Single(events);
    }
}
