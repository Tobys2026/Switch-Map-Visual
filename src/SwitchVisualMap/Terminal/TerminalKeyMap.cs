using Avalonia.Input;

namespace SwitchVisualMap.Terminal;

/// <summary>Maps non-text keys to the bytes a switch console expects. Printable characters arrive through text input instead.</summary>
public static class TerminalKeyMap
{
    public static string? ToSequence(Key key, KeyModifiers mods)
    {
        bool ctrl = mods.HasFlag(KeyModifiers.Control);
        bool shift = mods.HasFlag(KeyModifiers.Shift);
        bool alt = mods.HasFlag(KeyModifiers.Alt);

        if (ctrl && !shift && !alt && key >= Key.A && key <= Key.Z)
            return ((char)(key - Key.A + 1)).ToString();                        // Ctrl+A..Z -> 0x01..0x1A (Ctrl+C interrupts)

        if (ctrl && key == Key.OemOpenBrackets)
            return "\x1b";

        if (ctrl && shift && key == Key.D6)
            return "\x1e";                                                      // Cisco escape sequence prefix

        if (alt && !ctrl && key >= Key.A && key <= Key.Z)
        {
            char letter = (char)('a' + (key - Key.A));
            return "\x1b" + (shift ? char.ToUpperInvariant(letter) : letter);   // Alt+B / Alt+F word moves in IOS
        }

        if (ctrl || alt)
            return null;

        return key switch
        {
            Key.Enter => "\r",
            Key.Back => "\b",           // IOS and PowerConnect both accept BS as erase
            Key.Tab => "\t",            // command completion
            Key.Escape => "\x1b",
            Key.Up => "\x1b[A",
            Key.Down => "\x1b[B",
            Key.Right => "\x1b[C",
            Key.Left => "\x1b[D",
            Key.Home => "\x01",         // beginning of line (Ctrl+A)
            Key.End => "\x05",          // end of line (Ctrl+E)
            Key.Delete => "\x04",       // delete char under cursor (Ctrl+D)
            _ => null
        };
    }
}
