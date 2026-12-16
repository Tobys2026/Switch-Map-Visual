using SwitchVisualMap.Terminal;

namespace SwitchVisualMap.Tests;

public class TerminalEmulatorTests
{
    private static string Screen(TerminalEmulator t) => t.GetAllText();

    [Fact]
    public void PlainTextAndNewlines()
    {
        var t = new TerminalEmulator();
        t.Feed("Switch#show version\r\nCisco IOS\r\nSwitch#");
        Assert.Equal("Switch#show version\nCisco IOS\nSwitch#", Screen(t));
        Assert.Equal("Switch#", t.CurrentLineText());
    }

    [Fact]
    public void BackspaceRedrawAsIosSendsIt()
    {
        // IOS echoes an erased character as BS, space, BS
        var t = new TerminalEmulator();
        t.Feed("Switch#shw\b \b");
        t.Feed("ow");
        Assert.Equal("Switch#show", t.CurrentLineText());
    }

    [Fact]
    public void CarriageReturnOverwrites()
    {
        var t = new TerminalEmulator();
        t.Feed("Switch#abcdef\rSwitch#xy");
        Assert.Equal("Switch#xycdef", t.CurrentLineText());
    }

    [Fact]
    public void EraseLineAndCursorMovement()
    {
        var t = new TerminalEmulator();
        t.Feed("Switch#show vlan");
        t.Feed("\x1b[2K\rSwitch#");            // history recall: clear line, redraw prompt
        Assert.Equal("Switch#", t.CurrentLineText());

        t.Feed("show ip");
        t.Feed("\x1b[3D\x1b[K");               // left 3, erase to end
        Assert.Equal("Switch#show", t.CurrentLineText());
    }

    [Fact]
    public void AnsiColoursAreStoredPerCell()
    {
        var t = new TerminalEmulator();
        t.Feed("\x1b[31mred\x1b[0m ok");
        var row = t.Snapshot(0, 1)[0];
        Assert.Equal(2, row[0].Attr.Fg);       // ANSI red = index 1, stored +1
        Assert.Equal(0, row[4].Attr.Fg);
        Assert.Equal("red ok", t.CurrentLineText());
    }

    [Fact]
    public void SequencesSplitAcrossReadsStillParse()
    {
        var t = new TerminalEmulator();
        t.Feed("abc\x1b");
        t.Feed("[2");
        t.Feed("D");                           // ESC [ 2 D : left two
        t.Feed("X");
        Assert.Equal("aXc", t.CurrentLineText());
    }

    [Fact]
    public void LongLinesWrapAtTheColumnLimit()
    {
        var t = new TerminalEmulator();
        t.Resize(20, 24);
        t.Feed(new string('x', 25));
        Assert.Equal(new string('x', 20) + "\n" + new string('x', 5), Screen(t));
    }

    [Fact]
    public void OscAndCharsetSequencesAreIgnored()
    {
        var t = new TerminalEmulator();
        t.Feed("\x1b]0;title\a\x1b(Bhello\x1b[?25l");
        Assert.Equal("hello", Screen(t));
    }

    [Fact]
    public void ClearScreenKeepsOldOutputInScrollback()
    {
        var t = new TerminalEmulator();
        t.Resize(80, 5);
        t.Feed("one\r\ntwo\r\n");
        t.Feed("\x1b[2J\x1b[H");
        t.Feed("fresh");
        Assert.Equal("fresh", t.CurrentLineText());
        Assert.Contains("one", Screen(t));     // still reachable by scrolling back
    }

    [Fact]
    public void TabsAdvanceToEightColumnStops()
    {
        var t = new TerminalEmulator();
        t.Feed("ab\tc");
        Assert.Equal("ab      c", t.CurrentLineText());
    }

    [Fact]
    public void ScrollbackIsBounded()
    {
        var t = new TerminalEmulator();
        for (int i = 0; i < TerminalEmulator.MaxScrollback + 2000; i++) t.Feed($"line {i}\r\n");
        Assert.True(t.LineCount <= TerminalEmulator.MaxScrollback + 501);
        Assert.Contains("line " + (TerminalEmulator.MaxScrollback + 1999), Screen(t));
    }

    [Fact]
    public void GetTextReturnsTheSelectedRange()
    {
        var t = new TerminalEmulator();
        t.Feed("first line\r\nsecond line\r\n");
        Assert.Equal("rst line\nsecond", t.GetText((0, 2), (1, 6)));
    }
}
