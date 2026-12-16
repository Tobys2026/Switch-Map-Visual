using Avalonia.Input;
using SwitchVisualMap.Terminal;

namespace SwitchVisualMap.Tests;

public class TerminalKeyMapTests
{
    [Theory]
    [InlineData(Key.Enter, KeyModifiers.None, "\r")]
    [InlineData(Key.Back, KeyModifiers.None, "\b")]
    [InlineData(Key.Tab, KeyModifiers.None, "\t")]
    [InlineData(Key.Up, KeyModifiers.None, "\x1b[A")]
    [InlineData(Key.Down, KeyModifiers.None, "\x1b[B")]
    [InlineData(Key.Right, KeyModifiers.None, "\x1b[C")]
    [InlineData(Key.Left, KeyModifiers.None, "\x1b[D")]
    [InlineData(Key.C, KeyModifiers.Control, "\x03")]                      // interrupt
    [InlineData(Key.Z, KeyModifiers.Control, "\x1a")]                      // end config mode
    [InlineData(Key.A, KeyModifiers.Control, "\x01")]
    [InlineData(Key.D6, KeyModifiers.Control | KeyModifiers.Shift, "\x1e")]
    [InlineData(Key.B, KeyModifiers.Alt, "\u001bb")]
    [InlineData(Key.F, KeyModifiers.Alt | KeyModifiers.Shift, "\u001bF")]
    public void KeysMapToConsoleBytes(Key key, KeyModifiers mods, string expected)
        => Assert.Equal(expected, TerminalKeyMap.ToSequence(key, mods));

    [Theory]
    [InlineData(Key.A, KeyModifiers.None)]                                  // printable: arrives as text input
    [InlineData(Key.Space, KeyModifiers.None)]
    [InlineData(Key.F5, KeyModifiers.None)]
    [InlineData(Key.Enter, KeyModifiers.Control)]
    public void OtherKeysAreNotMapped(Key key, KeyModifiers mods)
        => Assert.Null(TerminalKeyMap.ToSequence(key, mods));
}
