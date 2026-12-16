using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using SwitchVisualMap.Terminal;

namespace SwitchVisualMap.Views;

/// <summary>
/// Draws a <see cref="TerminalEmulator"/> and turns keystrokes into the bytes a switch console expects.
/// Ctrl+C is sent to the switch (it interrupts); copy is Ctrl+Shift+C or Ctrl+Insert, paste Ctrl+Shift+V or Shift+Insert.
/// </summary>
public sealed class TerminalControl : Control
{
    public static readonly StyledProperty<TerminalEmulator?> EmulatorProperty =
        AvaloniaProperty.Register<TerminalControl, TerminalEmulator?>(nameof(Emulator));

    public TerminalEmulator? Emulator
    {
        get => GetValue(EmulatorProperty);
        set => SetValue(EmulatorProperty, value);
    }

    /// <summary>Raised with the bytes to send to the switch.</summary>
    public event Action<string>? DataEntered;

    private static readonly Color DefaultFg = Color.Parse("#cfcfd2");
    private static readonly Color DefaultBg = Color.Parse("#121213");
    private static readonly Color[] Ansi =
    {
        Color.Parse("#2b2e33"), Color.Parse("#e0605a"), Color.Parse("#4caf7a"), Color.Parse("#d9a441"),
        Color.Parse("#5b9bd5"), Color.Parse("#b57bd1"), Color.Parse("#4cb8c4"), Color.Parse("#c5c9d0"),
        Color.Parse("#555b66"), Color.Parse("#f0908b"), Color.Parse("#7ccf9f"), Color.Parse("#e8bf6a"),
        Color.Parse("#8bbbe6"), Color.Parse("#cfa3e2"), Color.Parse("#7fd3dc"), Color.Parse("#ffffff"),
    };

    private readonly Dictionary<Color, IBrush> _brushes = new();
    private readonly Typeface _typeface;
    private const double MaxFontSize = 12.5;
    private const double MinFontSize = 9;
    private double FontSize = MaxFontSize;
    private double _cw = 8, _ch = 16;

    private TerminalEmulator? _attached;
    private bool _invalidatePending;
    private int _scrollBack;                       // lines scrolled up from the bottom
    private (int Line, int Col)? _selStart, _selEnd;
    private bool _selecting;

    public TerminalControl()
    {
        Focusable = true;
        Cursor = new Cursor(StandardCursorType.Ibeam);
        ClipToBounds = true;
        _typeface = new Typeface(new FontFamily(
            "Liberation Mono, Cascadia Mono, Consolas, Menlo, Courier New, monospace"));
        MeasureCell();

        ContextMenu = new ContextMenu
        {
            ItemsSource = new[]
            {
                MenuEntry("Copy selection", (_, _) => CopySelection()),
                MenuEntry("Paste", async (_, _) => await PasteAsync()),
                MenuEntry("Select all", (_, _) => SelectAll()),
                MenuEntry("Clear screen", (_, _) => { Emulator?.Clear(); _scrollBack = 0; ClearSelection(); }),
            }
        };
    }

    private static MenuItem MenuEntry(string header, EventHandler<RoutedEventArgs> click)
    {
        var item = new MenuItem { Header = header };
        item.Click += click;
        return item;
    }

    private void MeasureCell()
    {
        var ft = new FormattedText("M", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            _typeface, FontSize, Brushes.White);
        _cw = Math.Max(1, ft.Width);
        _ch = Math.Max(1, Math.Ceiling(ft.Height));
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == EmulatorProperty)
        {
            if (_attached != null) _attached.Changed -= OnEmulatorChanged;
            _attached = change.NewValue as TerminalEmulator;
            if (_attached != null) _attached.Changed += OnEmulatorChanged;
            ApplySize(Bounds.Size);
            InvalidateVisual();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_attached != null) _attached.Changed -= OnEmulatorChanged;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_attached != null)
        {
            _attached.Changed -= OnEmulatorChanged;
            _attached.Changed += OnEmulatorChanged;
        }
    }

    private void OnEmulatorChanged()
    {
        // Output arrives on the serial thread; coalesce redraws onto the UI thread
        if (_invalidatePending) return;
        _invalidatePending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _invalidatePending = false;
            InvalidateVisual();
        }, DispatcherPriority.Render);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        ApplySize(finalSize);
        return base.ArrangeOverride(finalSize);
    }

    private void ApplySize(Size size)
    {
        if (_attached == null || size.Width < 1 || size.Height < 1) return;

        // Shrink the text in a narrow window so the 80 columns still fit
        double cellPerPoint = _cw / FontSize;
        double fit = Math.Clamp(Math.Floor(size.Width / 80 / cellPerPoint * 4) / 4, MinFontSize, MaxFontSize);
        if (fit != FontSize)
        {
            FontSize = fit;
            MeasureCell();
            InvalidateVisual();
        }
        // Never narrower than the 80 columns switches format for
        int cols = Math.Max(80, (int)(size.Width / _cw));
        int rows = Math.Max(2, (int)(size.Height / _ch));
        _attached.Resize(cols, rows);
    }

    // ------------------------------------------------------------------ drawing

    private IBrush Brush(Color c)
    {
        if (!_brushes.TryGetValue(c, out var b))
            _brushes[c] = b = new SolidColorBrush(c);
        return b;
    }

    private static Color FgColor(CellAttr a)
    {
        int idx = a.Fg;
        if (idx == 0) return DefaultFg;
        idx -= 1;
        if (a.Bold && idx < 8) idx += 8;
        return Ansi[idx];
    }

    private static Color BgColor(CellAttr a) => a.Bg == 0 ? DefaultBg : Ansi[a.Bg - 1];

    private (int First, int Rows) VisibleWindow(TerminalEmulator em)
    {
        int rows = Math.Max(1, (int)(Bounds.Height / _ch));
        int total = em.LineCount;
        int maxBack = Math.Max(0, total - rows);
        _scrollBack = Math.Clamp(_scrollBack, 0, maxBack);
        int first = Math.Max(0, total - rows - _scrollBack);
        return (first, rows);
    }

    public override void Render(DrawingContext ctx)
    {
        ctx.FillRectangle(Brush(DefaultBg), new Rect(Bounds.Size));
        var em = Emulator;
        if (em == null) return;

        var (first, rows) = VisibleWindow(em);
        var lines = em.Snapshot(first, rows);
        var (selA, selB) = NormalisedSelection();

        for (int r = 0; r < lines.Count; r++)
        {
            int lineIndex = first + r;
            var cells = lines[r];
            double y = r * _ch;

            // Selection highlight
            if (selA.HasValue && lineIndex >= selA.Value.Line && lineIndex <= selB!.Value.Line)
            {
                int from = lineIndex == selA.Value.Line ? selA.Value.Col : 0;
                int to = lineIndex == selB.Value.Line ? selB.Value.Col : Math.Max(cells.Length, 80);
                if (to > from)
                    ctx.FillRectangle(Brush(Color.Parse("#38465a")), new Rect(from * _cw, y, (to - from) * _cw, _ch));
            }

            int i = 0;
            while (i < cells.Length)
            {
                var attr = cells[i].Attr;
                int j = i + 1;
                while (j < cells.Length && cells[j].Attr == attr) j++;

                var fg = FgColor(attr);
                var bg = BgColor(attr);
                if (attr.Reverse)
                    (fg, bg) = (attr.Bg == 0 ? DefaultBg : bg, attr.Fg == 0 ? DefaultFg : FgColor(attr));

                double x = i * _cw;
                if (attr.Bg != 0 || attr.Reverse)
                    ctx.FillRectangle(Brush(bg), new Rect(x, y, (j - i) * _cw, _ch));

                var chars = new char[j - i];
                bool blank = true;
                for (int k = i; k < j; k++)
                {
                    chars[k - i] = cells[k].Ch;
                    if (cells[k].Ch != ' ') blank = false;
                }

                if (!blank)
                {
                    var ft = new FormattedText(new string(chars), CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                        _typeface, FontSize, Brush(fg));
                    ctx.DrawText(ft, new Point(x, y));
                }

                if (attr.Underline)
                    ctx.FillRectangle(Brush(fg), new Rect(x, y + _ch - 1.5, (j - i) * _cw, 1));

                i = j;
            }
        }

        DrawCursor(ctx, em, first, rows, lines);
    }

    private void DrawCursor(DrawingContext ctx, TerminalEmulator em, int first, int rows, List<Cell[]> lines)
    {
        var (cl, cc) = em.Cursor;
        int row = cl - first;
        if (row < 0 || row >= rows) return;

        var rect = new Rect(cc * _cw, row * _ch, _cw, _ch);
        var cursorBrush = Brush(Color.Parse("#e6e8ec"));

        if (!IsFocused)
        {
            ctx.DrawRectangle(null, new Pen(cursorBrush, 1), rect.Deflate(0.5));
            return;
        }

        ctx.FillRectangle(cursorBrush, rect);
        if (row < lines.Count && cc < lines[row].Length && lines[row][cc].Ch != ' ')
        {
            var ft = new FormattedText(lines[row][cc].Ch.ToString(), CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, _typeface, FontSize, Brush(DefaultBg));
            ctx.DrawText(ft, rect.TopLeft);
        }
    }

    protected override void OnGotFocus(FocusChangedEventArgs e) { base.OnGotFocus(e); InvalidateVisual(); }
    protected override void OnLostFocus(FocusChangedEventArgs e) { base.OnLostFocus(e); InvalidateVisual(); }

    // ------------------------------------------------------------------ keyboard

    private void Send(string data)
    {
        if (data.Length == 0) return;
        _scrollBack = 0;
        ClearSelection();
        DataEntered?.Invoke(data);
        InvalidateVisual();
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        base.OnTextInput(e);
        if (string.IsNullOrEmpty(e.Text)) return;

        // Printable characters only; control keys are mapped in OnKeyDown
        var filtered = new System.Text.StringBuilder();
        foreach (char c in e.Text)
            if (c >= ' ' && c != '\x7F') filtered.Append(c);

        if (filtered.Length > 0) Send(filtered.ToString());
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var mods = e.KeyModifiers;
        bool ctrl = mods.HasFlag(KeyModifiers.Control);
        bool shift = mods.HasFlag(KeyModifiers.Shift);
        bool alt = mods.HasFlag(KeyModifiers.Alt);
        bool meta = mods.HasFlag(KeyModifiers.Meta);

        // Terminal-emulator conveniences that must not reach the switch
        if ((ctrl && shift && e.Key == Key.C) || (ctrl && !shift && e.Key == Key.Insert) || (meta && e.Key == Key.C))
        {
            CopySelection(); e.Handled = true; return;
        }
        if ((ctrl && shift && e.Key == Key.V) || (shift && !ctrl && e.Key == Key.Insert) || (meta && e.Key == Key.V))
        {
            _ = PasteAsync(); e.Handled = true; return;
        }
        if (ctrl && shift && e.Key == Key.A)
        {
            SelectAll(); e.Handled = true; return;
        }
        if (shift && (e.Key == Key.PageUp || e.Key == Key.PageDown || e.Key == Key.Home || e.Key == Key.End))
        {
            int page = Math.Max(1, (int)(Bounds.Height / _ch) - 1);
            _scrollBack = e.Key switch
            {
                Key.PageUp => _scrollBack + page,
                Key.PageDown => Math.Max(0, _scrollBack - page),
                Key.Home => int.MaxValue / 2,
                _ => 0
            };
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        string? seq = TerminalKeyMap.ToSequence(e.Key, mods);

        if (seq != null)
        {
            Send(seq);
            e.Handled = true;
        }
    }

    // ------------------------------------------------------------------ clipboard

    private async System.Threading.Tasks.Task PasteAsync()
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard == null) return;
        string? text = await clipboard.TryGetTextAsync();
        if (string.IsNullOrEmpty(text)) return;
        Send(text.Replace("\r\n", "\r").Replace('\n', '\r'));
    }

    private async void CopySelection()
    {
        var em = Emulator;
        var (a, b) = NormalisedSelection();
        if (em == null || !a.HasValue) return;
        string text = em.GetText(a.Value, b!.Value);
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard != null && text.Length > 0)
            await clipboard.SetTextAsync(text);
    }

    private void SelectAll()
    {
        var em = Emulator;
        if (em == null) return;
        _selStart = (0, 0);
        _selEnd = (em.LineCount - 1, 1000);
        InvalidateVisual();
    }

    // ------------------------------------------------------------------ mouse

    private (int Line, int Col) CellAt(Point p)
    {
        var em = Emulator;
        if (em == null) return (0, 0);
        var (first, rows) = VisibleWindow(em);
        int row = Math.Clamp((int)(p.Y / _ch), 0, rows - 1);
        int col = Math.Max(0, (int)(p.X / _cw));
        return (first + row, col);
    }

    private void ClearSelection()
    {
        _selStart = _selEnd = null;
    }

    private ((int Line, int Col)? A, (int Line, int Col)? B) NormalisedSelection()
    {
        if (_selStart is not { } s || _selEnd is not { } e || s == e) return (null, null);
        return (s.Line < e.Line || (s.Line == e.Line && s.Col <= e.Col)) ? (s, e) : (e, s);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        var props = e.GetCurrentPoint(this).Properties;
        if (props.IsLeftButtonPressed)
        {
            _selStart = _selEnd = CellAt(e.GetPosition(this));
            _selecting = true;
            e.Pointer.Capture(this);
            InvalidateVisual();
        }
        else if (props.IsMiddleButtonPressed)
        {
            _ = PasteAsync();                                                   // X11-style middle-click paste of clipboard
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_selecting) return;
        _selEnd = CellAt(e.GetPosition(this));
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_selecting) return;
        _selecting = false;
        e.Pointer.Capture(null);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        _scrollBack = Math.Max(0, _scrollBack + (int)Math.Round(e.Delta.Y * 3));
        InvalidateVisual();
        e.Handled = true;
    }
}
