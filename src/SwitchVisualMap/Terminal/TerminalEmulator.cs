using System;
using System.Collections.Generic;
using System.Text;

namespace SwitchVisualMap.Terminal;

/// <summary>Colour / style of one cell. Colours are palette indexes: 0 = default, 1-16 = ANSI 0-15 (plus one).</summary>
public readonly record struct CellAttr(byte Fg, byte Bg, bool Bold, bool Underline, bool Reverse)
{
    public static readonly CellAttr Default = new(0, 0, false, false, false);
}

public readonly record struct Cell(char Ch, CellAttr Attr);

/// <summary>
/// A small VT100/ANSI terminal screen with scrollback, enough for network-device consoles (IOS, PowerConnect, ...):
/// cursor movement, erase, backspace redraws, colours, tabs and line wrap. Thread-safe: bytes are fed from the serial
/// thread while the UI reads snapshots.
/// </summary>
public sealed class TerminalEmulator
{
    private enum State { Normal, Escape, Csi, Osc, OscEscape, SkipOne }

    private readonly object _lock = new();
    private readonly List<List<Cell>> _lines = new() { new List<Cell>() };

    private int _line;          // cursor line (absolute index into _lines)
    private int _col;           // cursor column
    private bool _pendingWrap;  // cursor sits past the last column; the next printable wraps
    private CellAttr _attr = CellAttr.Default;
    private int _savedLine, _savedCol;

    private State _state = State.Normal;
    private readonly StringBuilder _csi = new();

    public const int MaxScrollback = 5000;

    public int Columns { get; private set; } = 80;
    public int Rows { get; private set; } = 24;

    /// <summary>Raised (on the feeding thread) after output changed the screen.</summary>
    public event Action? Changed;

    public void Resize(int columns, int rows)
    {
        lock (_lock)
        {
            Columns = Math.Max(20, columns);
            Rows = Math.Max(2, rows);
        }
    }

    public int LineCount { get { lock (_lock) return _lines.Count; } }

    public (int Line, int Col) Cursor { get { lock (_lock) return (_line, Math.Min(_col, Columns - 1)); } }

    /// <summary>Text of the line the cursor is on, trailing blanks trimmed. Used to tell whether the console sits at a clean prompt.</summary>
    public string CurrentLineText()
    {
        lock (_lock) return LineText(_lines[_line]);
    }

    /// <summary>Copies lines [first, first+count) for drawing.</summary>
    public List<Cell[]> Snapshot(int first, int count)
    {
        lock (_lock)
        {
            var result = new List<Cell[]>(count);
            for (int i = first; i < first + count && i < _lines.Count; i++)
            {
                if (i < 0) { result.Add(Array.Empty<Cell>()); continue; }
                result.Add(_lines[i].ToArray());
            }
            return result;
        }
    }

    public string GetAllText()
    {
        lock (_lock)
        {
            var sb = new StringBuilder();
            int last = _lines.Count - 1;
            while (last > 0 && _lines[last].Count == 0) last--;
            for (int i = 0; i <= last; i++)
            {
                sb.Append(LineText(_lines[i]));
                if (i < last) sb.Append('\n');
            }
            return sb.ToString();
        }
    }

    /// <summary>Text between two (line, col) positions, inclusive of start, exclusive of end.</summary>
    public string GetText((int Line, int Col) from, (int Line, int Col) to)
    {
        lock (_lock)
        {
            if (from.Line > to.Line || (from.Line == to.Line && from.Col > to.Col))
                (from, to) = (to, from);

            var sb = new StringBuilder();
            for (int l = Math.Max(0, from.Line); l <= to.Line && l < _lines.Count; l++)
            {
                var line = _lines[l];
                int start = l == from.Line ? from.Col : 0;
                int end = l == to.Line ? to.Col : int.MaxValue;
                var part = new StringBuilder();
                for (int c = start; c < end && c < line.Count; c++) part.Append(line[c].Ch);
                string text = l == to.Line ? part.ToString() : part.ToString().TrimEnd();
                sb.Append(text);
                if (l < to.Line) sb.Append('\n');
            }
            return sb.ToString();
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _lines.Clear();
            _lines.Add(new List<Cell>());
            _line = 0;
            _col = 0;
            _pendingWrap = false;
            _attr = CellAttr.Default;
        }
        Changed?.Invoke();
    }

    public void Feed(string data)
    {
        if (string.IsNullOrEmpty(data)) return;

        lock (_lock)
        {
            foreach (char c in data)
                Process(c);
        }
        Changed?.Invoke();
    }

    // ------------------------------------------------------------------ parser

    private void Process(char c)
    {
        switch (_state)
        {
            case State.Normal:
                ProcessNormal(c);
                return;

            case State.Escape:
                ProcessEscape(c);
                return;

            case State.Csi:
                if (c >= '@' && c <= '~')
                {
                    ExecuteCsi(c, _csi.ToString());
                    _csi.Clear();
                    _state = State.Normal;
                }
                else if (c == '\x1B')
                {
                    _csi.Clear();
                    _state = State.Escape;
                }
                else if (c >= ' ')
                {
                    if (_csi.Length < 64) _csi.Append(c);
                }
                else
                {
                    // Control characters inside a sequence still act (e.g. CR, LF, BS)
                    ProcessNormal(c);
                }
                return;

            case State.Osc:
                if (c == '\a') _state = State.Normal;
                else if (c == '\x1B') _state = State.OscEscape;
                return;

            case State.OscEscape:
                _state = c == '\\' ? State.Normal : State.Osc;
                return;

            case State.SkipOne:
                _state = State.Normal;
                return;
        }
    }

    private void ProcessNormal(char c)
    {
        switch (c)
        {
            case '\x1B': _state = State.Escape; break;
            case '\r': _col = 0; _pendingWrap = false; break;
            case '\n':
            case '\v':
            case '\f': LineFeed(); break;
            case '\b':
                _pendingWrap = false;
                if (_col > 0) _col--;
                break;
            case '\t':
                _pendingWrap = false;
                _col = Math.Min(Columns - 1, ((_col / 8) + 1) * 8);
                break;
            case '\a':
            case '\0':
                break;
            default:
                if (c >= ' ' && c != '\x7F')
                    Put(c);
                break;
        }
    }

    private void ProcessEscape(char c)
    {
        _state = State.Normal;
        switch (c)
        {
            case '[': _csi.Clear(); _state = State.Csi; break;
            case ']': _state = State.Osc; break;
            case '(': case ')': case '*': case '+': case '#': case '%':
                _state = State.SkipOne; break;          // charset / line-size selections: ignore the next byte
            case '7': _savedLine = _line; _savedCol = _col; break;
            case '8': _line = Math.Min(_savedLine, _lines.Count - 1); _col = _savedCol; _pendingWrap = false; break;
            case 'D': LineFeed(); break;
            case 'E': _col = 0; LineFeed(); break;
            case 'M': if (_line > 0) _line--; break;
            case 'c': ResetScreen(); break;
        }
    }

    private void ResetScreen()
    {
        _attr = CellAttr.Default;
        _col = 0;
        _pendingWrap = false;
        EraseDisplay(2);
    }

    private void ExecuteCsi(char final, string raw)
    {
        // Private-mode sequences (ESC [ ? ... h/l) change terminal modes we don't model: ignore.
        if (raw.StartsWith('?') || raw.StartsWith('>') || raw.StartsWith('='))
            return;

        int[] p = ParseParams(raw);
        int P(int i, int def) => i < p.Length && p[i] > 0 ? p[i] : def;
        _pendingWrap = false;

        switch (final)
        {
            case 'A': _line = Math.Max(ScreenTop(), _line - P(0, 1)); break;
            case 'B': MoveDown(P(0, 1)); break;
            case 'C': _col = Math.Min(Columns - 1, _col + P(0, 1)); break;
            case 'D': _col = Math.Max(0, _col - P(0, 1)); break;
            case 'E': MoveDown(P(0, 1)); _col = 0; break;
            case 'F': _line = Math.Max(ScreenTop(), _line - P(0, 1)); _col = 0; break;
            case 'G': _col = Math.Min(Columns - 1, P(0, 1) - 1); break;
            case 'H':
            case 'f':
                MoveTo(P(0, 1) - 1, P(1, 1) - 1);
                break;
            case 'd': MoveTo(P(0, 1) - 1, _col); break;
            case 'J': EraseDisplay(p.Length > 0 ? p[0] : 0); break;
            case 'K': EraseLine(p.Length > 0 ? p[0] : 0); break;
            case 'X': EraseChars(P(0, 1)); break;
            case 'P': DeleteChars(P(0, 1)); break;
            case '@': InsertChars(P(0, 1)); break;
            case 'm': ApplySgr(p); break;
            case 's': _savedLine = _line; _savedCol = _col; break;
            case 'u': _line = Math.Min(_savedLine, _lines.Count - 1); _col = _savedCol; break;
        }
    }

    private static int[] ParseParams(string raw)
    {
        if (raw.Length == 0) return Array.Empty<int>();
        var parts = raw.Split(';');
        var result = new int[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            string digits = parts[i];
            int colon = digits.IndexOf(':');
            if (colon >= 0) digits = digits.Substring(0, colon);
            int.TryParse(digits, out result[i]);
        }
        return result;
    }

    // ------------------------------------------------------------------ screen operations

    private int ScreenTop() => Math.Max(0, _lines.Count - Rows);

    private void MoveTo(int row, int col)
    {
        int target = ScreenTop() + Math.Max(0, row);
        while (_lines.Count <= target) _lines.Add(new List<Cell>());
        _line = target;
        _col = Math.Min(Columns - 1, Math.Max(0, col));
    }

    private void MoveDown(int n)
    {
        // Down never scrolls on its own; it stops at the last line of the buffer
        _line = Math.Min(_lines.Count - 1, _line + n);
    }

    private void LineFeed()
    {
        _pendingWrap = false;
        _line++;
        if (_line >= _lines.Count)
        {
            _lines.Add(new List<Cell>());
            TrimScrollback();
        }
    }

    private void TrimScrollback()
    {
        if (_lines.Count <= MaxScrollback + 500) return;
        int drop = _lines.Count - MaxScrollback;
        _lines.RemoveRange(0, drop);
        _line = Math.Max(0, _line - drop);
        _savedLine = Math.Max(0, _savedLine - drop);
        ScrollbackTrimmed?.Invoke(drop);
    }

    /// <summary>Raised when old lines were dropped; argument is how many (selection indexes shift by that much).</summary>
    public event Action<int>? ScrollbackTrimmed;

    private void Put(char c)
    {
        if (_pendingWrap)
        {
            _col = 0;
            LineFeed();
        }

        var line = _lines[_line];
        while (line.Count < _col) line.Add(new Cell(' ', CellAttr.Default));
        var cell = new Cell(c, _attr);
        if (_col < line.Count) line[_col] = cell; else line.Add(cell);

        if (_col >= Columns - 1)
        {
            _col = Columns - 1;
            _pendingWrap = true;
        }
        else
        {
            _col++;
        }
    }

    private void EraseLine(int mode)
    {
        var line = _lines[_line];
        int col = Math.Min(_col, Columns - 1);
        switch (mode)
        {
            case 0:
                if (col < line.Count) line.RemoveRange(col, line.Count - col);
                break;
            case 1:
                for (int i = 0; i <= col && i < line.Count; i++) line[i] = new Cell(' ', CellAttr.Default);
                break;
            case 2:
                line.Clear();
                break;
        }
    }

    private void EraseDisplay(int mode)
    {
        switch (mode)
        {
            case 0:
                EraseLine(0);
                for (int i = _line + 1; i < _lines.Count; i++) _lines[i].Clear();
                break;
            case 1:
                EraseLine(1);
                for (int i = ScreenTop(); i < _line; i++) _lines[i].Clear();
                break;
            case 2:
            case 3:
                // Push what is on screen into scrollback and start on a clean screen
                for (int i = 0; i < Rows; i++) _lines.Add(new List<Cell>());
                _line = _lines.Count - Rows;
                _col = 0;
                TrimScrollback();
                break;
        }
    }

    private void EraseChars(int n)
    {
        var line = _lines[_line];
        for (int i = _col; i < _col + n && i < line.Count; i++)
            line[i] = new Cell(' ', CellAttr.Default);
    }

    private void DeleteChars(int n)
    {
        var line = _lines[_line];
        if (_col >= line.Count) return;
        line.RemoveRange(_col, Math.Min(n, line.Count - _col));
    }

    private void InsertChars(int n)
    {
        var line = _lines[_line];
        while (line.Count < _col) line.Add(new Cell(' ', CellAttr.Default));
        for (int i = 0; i < n; i++) line.Insert(_col, new Cell(' ', _attr));
        if (line.Count > Columns) line.RemoveRange(Columns, line.Count - Columns);
    }

    private void ApplySgr(int[] p)
    {
        if (p.Length == 0) { _attr = CellAttr.Default; return; }

        for (int i = 0; i < p.Length; i++)
        {
            int v = p[i];
            switch (v)
            {
                case 0: _attr = CellAttr.Default; break;
                case 1: _attr = _attr with { Bold = true }; break;
                case 4: _attr = _attr with { Underline = true }; break;
                case 7: _attr = _attr with { Reverse = true }; break;
                case 22: _attr = _attr with { Bold = false }; break;
                case 24: _attr = _attr with { Underline = false }; break;
                case 27: _attr = _attr with { Reverse = false }; break;
                case 39: _attr = _attr with { Fg = 0 }; break;
                case 49: _attr = _attr with { Bg = 0 }; break;
                case >= 30 and <= 37: _attr = _attr with { Fg = (byte)(v - 30 + 1) }; break;
                case >= 90 and <= 97: _attr = _attr with { Fg = (byte)(v - 90 + 9) }; break;
                case >= 40 and <= 47: _attr = _attr with { Bg = (byte)(v - 40 + 1) }; break;
                case >= 100 and <= 107: _attr = _attr with { Bg = (byte)(v - 100 + 9) }; break;
                case 38:
                case 48:
                    // 256-colour / truecolour: consume the arguments, keep default colour
                    if (i + 1 < p.Length) i += p[i + 1] == 5 ? 2 : p[i + 1] == 2 ? 4 : 1;
                    break;
            }
        }
    }

    private static string LineText(List<Cell> line)
    {
        var sb = new StringBuilder(line.Count);
        foreach (var cell in line) sb.Append(cell.Ch);
        return sb.ToString().TrimEnd();
    }
}
