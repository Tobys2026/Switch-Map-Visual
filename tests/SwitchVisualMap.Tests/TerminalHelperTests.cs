using SwitchVisualMap.Services;

namespace SwitchVisualMap.Tests;

public class TerminalHelperTests
{
    [Fact]
    public void StripsAnsiEscapeSequences() =>
        Assert.Equal("hello", TerminalHelper.CleanOutput("\x1B[1;32mhello\x1B[0m"));

    [Fact]
    public void AppliesBackspaces() =>
        Assert.Equal("show", TerminalHelper.CleanOutput("shxx\b\bow"));

    [Fact]
    public void RemovesCiscoSyslogLines()
    {
        string cleaned = TerminalHelper.CleanOutput(
            "line one\r\n%LINK-3-UPDOWN: Interface Fa0/1, changed state to up\r\nline two\r\n");
        Assert.DoesNotContain("%LINK", cleaned);
        Assert.Contains("line one", cleaned);
        Assert.Contains("line two", cleaned);
    }

    [Fact]
    public void RemovesDellSyslogLines()
    {
        string cleaned = TerminalHelper.CleanOutput("line one\r\n%LINK-W-Down:  gi1/0/7\r\nline two\r\n");
        Assert.DoesNotContain("%LINK", cleaned);
        Assert.Contains("line two", cleaned);
    }
}
