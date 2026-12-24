using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Attoy.Terminal;
using TerminalEmulator = Attoy.Terminal.TerminalEmulator;

namespace Attoy.App.Controls;

/// <summary>
/// Self-drawn terminal surface: renders the emulator grid with styles/colors and
/// forwards keyboard input to the attached session.
/// </summary>
public sealed class TerminalControl : Control
{
    private const double FontSize = 14;
    private static readonly FontFamily MonoFamily =
        new("Menlo, Monaco, Consolas, DejaVu Sans Mono, Liberation Mono, monospace");
    private static readonly Typeface RegularTypeface = new(MonoFamily, FontStyle.Normal, FontWeight.Normal);
    private static readonly Typeface BoldTypeface = new(MonoFamily, FontStyle.Normal, FontWeight.Bold);
    private static readonly Typeface ItalicTypeface = new(MonoFamily, FontStyle.Italic, FontWeight.Normal);
    private static readonly Typeface BoldItalicTypeface = new(MonoFamily, FontStyle.Italic, FontWeight.Bold);

    private static readonly Color DefaultForeground = Color.FromRgb(0xD4, 0xD4, 0xD4);
    private static readonly Color DefaultBackground = Color.FromRgb(0x0C, 0x0C, 0x0C);
    private static readonly Color CursorColor = Color.FromRgb(0xE5, 0xE5, 0xE5);
    private static readonly Color[] Ansi16 =
    [
        Color.FromRgb(0x00, 0x00, 0x00), Color.FromRgb(0xCD, 0x31, 0x31), Color.FromRgb(0x0D, 0xBC, 0x79), Color.FromRgb(0xE5, 0xE5, 0x10),
        Color.FromRgb(0x24, 0x72, 0xC8), Color.FromRgb(0xBC, 0x3F, 0xBC), Color.FromRgb(0x11, 0xA8, 0xCD), Color.FromRgb(0xE5, 0xE5, 0xE5),
        Color.FromRgb(0x66, 0x66, 0x66), Color.FromRgb(0xF1, 0x4C, 0x4C), Color.FromRgb(0x23, 0xD1, 0x8B), Color.FromRgb(0xF5, 0xF5, 0x43),
        Color.FromRgb(0x3B, 0x8E, 0xEA), Color.FromRgb(0xD6, 0x70, 0xD6), Color.FromRgb(0x29, 0xB8, 0xDB), Color.FromRgb(0xFF, 0xFF, 0xFF),
    ];
    private static readonly Dictionary<uint, IBrush> BrushCache = [];

    private TerminalEmulator? _terminal;
    private double _cellWidth;
    private double _cellHeight;
    private double _textOffsetY;
    private int _lastCols;
    private int _lastRows;

    public TerminalControl()
    {
        Focusable = true;
        ClipToBounds = true;
        FocusAdorner = null;
    }

    public event Action<byte[]>? Input;
    public event Action<int, int>? Resized;

    public TerminalEmulator? Terminal
    {
        get => _terminal;
        set
        {
            if (ReferenceEquals(_terminal, value)) return;
            _terminal = value;
            InvalidateVisual();
        }
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var result = base.ArrangeOverride(finalSize);
        EnsureMetrics();
        if (_terminal is not null && _cellWidth > 0 && _cellHeight > 0)
        {
            var cols = Math.Max(1, (int)(finalSize.Width / _cellWidth));
            var rows = Math.Max(1, (int)(finalSize.Height / _cellHeight));
            if (cols != _lastCols || rows != _lastRows)
            {
                _lastCols = cols;
                _lastRows = rows;
                Resized?.Invoke(cols, rows);
            }
        }
        return result;
    }

    private void EnsureMetrics()
    {
        if (_cellWidth > 0) return;
        var sample = MakeText("M", RegularTypeface, DefaultForeground);
        _cellWidth = Math.Max(1, sample.WidthIncludingTrailingWhitespace);
        _cellHeight = Math.Max(1, Math.Ceiling(sample.Height));
        _textOffsetY = Math.Max(0, (_cellHeight - sample.Height) / 2);
    }

    private static FormattedText MakeText(string text, Typeface typeface, Color color) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, FontSize, Brush(color));

    private static IBrush Brush(Color color)
    {
        var key = ((uint)color.A << 24) | ((uint)color.R << 16) | ((uint)color.G << 8) | color.B;
        if (BrushCache.TryGetValue(key, out var brush)) return brush;
        brush = new SolidColorBrush(color);
        BrushCache[key] = brush;
        return brush;
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var width = Bounds.Width;
        var height = Bounds.Height;
        context.FillRectangle(Brush(DefaultBackground), new Rect(0, 0, width, height));
        var term = _terminal;
        if (term is null) return;
        EnsureMetrics();
        var maxRows = Math.Min(term.Rows, (int)Math.Ceiling(height / _cellHeight));
        var maxCols = Math.Min(term.Columns, (int)Math.Ceiling(width / _cellWidth));

        for (var row = 0; row < maxRows; row++)
        {
            var line = term.GetRow(row);
            var y = row * _cellHeight;
            var col = 0;
            while (col < maxCols)
            {
                if (line[col].IsContinuation) { col++; continue; }
                var style = line[col].Style;
                var (fg, bg) = ResolvePair(style);
                var startCol = col;
                var text = new StringBuilder();
                while (col < maxCols)
                {
                    var next = line[col];
                    if (next.IsContinuation)
                    {
                        col++;
                        continue;
                    }
                    if (next.Style != style) break;
                    var nextSpan = Math.Max(1, next.Width);
                    if (bg != DefaultBackground)
                        context.FillRectangle(Brush(bg), new Rect(col * _cellWidth, y, nextSpan * _cellWidth, _cellHeight));
                    text.Append(next.Text);
                    col += nextSpan;
                }
                if (text.Length > 0)
                {
                    var typeface = (style.Bold, style.Italic) switch
                    {
                        (true, true) => BoldItalicTypeface,
                        (true, false) => BoldTypeface,
                        (false, true) => ItalicTypeface,
                        _ => RegularTypeface,
                    };
                    var formatted = MakeText(text.ToString(), typeface, fg);
                    if (style.Underline) formatted.SetTextDecorations(TextDecorations.Underline);
                    context.DrawText(formatted, new Point(startCol * _cellWidth, y + _textOffsetY));
                }
            }
        }

        if (term.CursorVisible && term.CursorRow < maxRows && term.CursorColumn < maxCols && IsFocused)
        {
            var x = term.CursorColumn * _cellWidth;
            var y = term.CursorRow * _cellHeight;
            context.FillRectangle(Brush(CursorColor), new Rect(x, y, _cellWidth, _cellHeight), 0.85f);
            var cell = term.GetCell(term.CursorRow, term.CursorColumn);
            var ch = cell.IsContinuation || string.IsNullOrEmpty(cell.Text) ? " " : cell.Text;
            var text = MakeText(ch, RegularTypeface, DefaultBackground);
            context.DrawText(text, new Point(x, y + _textOffsetY));
        }
    }

    private static (Color Fg, Color Bg) ResolvePair(TerminalStyle style)
    {
        var fg = ResolveColor(style.Foreground, DefaultForeground);
        var bg = ResolveColor(style.Background, DefaultBackground);
        if (style.Inverse) (fg, bg) = (bg, fg);
        if (style.Dim) fg = Color.FromArgb(180, fg.R, fg.G, fg.B);
        return (fg, bg);
    }

    private static Color ResolveColor(TerminalColor color, Color fallback) =>
        color.Kind switch
        {
            TerminalColorKind.Default => fallback,
            TerminalColorKind.Indexed => IndexedColor(color.Index),
            TerminalColorKind.Rgb => Color.FromRgb(color.R, color.G, color.B),
            _ => fallback,
        };

    private static Color IndexedColor(byte index)
    {
        if (index < 16) return Ansi16[index];
        if (index < 232)
        {
            var i = index - 16;
            var r = i / 36;
            var g = (i / 6) % 6;
            var b = i % 6;
            static byte Level(int v) => (byte)(v == 0 ? 0 : 55 + v * 40);
            return Color.FromRgb(Level(r), Level(g), Level(b));
        }
        var gray = (byte)(8 + (index - 232) * 10);
        return Color.FromRgb(gray, gray, gray);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        var term = _terminal;
        if (term is null) { base.OnKeyDown(e); return; }
        var modifiers = ToModifiers(e.KeyModifiers);
        if ((e.KeyModifiers & KeyModifiers.Control) != 0 &&
            e.Key >= Key.A && e.Key <= Key.Z)
        {
            var letter = (char)('A' + (e.Key - Key.A));
            Send(TerminalInput.EncodeControl(letter, modifiers.HasFlag(TerminalModifiers.Alt)));
            e.Handled = true;
            return;
        }
        var key = MapKey(e.Key);
        if (key != TerminalKey.Unknown)
        {
            Send(TerminalInput.EncodeKey(key, modifiers, term.ApplicationCursorKeys));
            e.Handled = true;
            return;
        }
        base.OnKeyDown(e);
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        if (!string.IsNullOrEmpty(e.Text))
        {
            var bytes = TerminalInput.EncodeText(e.Text);
            if (bytes.Length > 0)
            {
                Send(bytes);
                e.Handled = true;
                return;
            }
        }
        base.OnTextInput(e);
    }

    private void Send(byte[] bytes)
    {
        if (bytes.Length > 0) Input?.Invoke(bytes);
    }

    private static TerminalModifiers ToModifiers(KeyModifiers modifiers)
    {
        var result = TerminalModifiers.None;
        if (modifiers.HasFlag(KeyModifiers.Shift)) result |= TerminalModifiers.Shift;
        if (modifiers.HasFlag(KeyModifiers.Alt)) result |= TerminalModifiers.Alt;
        if (modifiers.HasFlag(KeyModifiers.Control)) result |= TerminalModifiers.Control;
        return result;
    }

    private static TerminalKey MapKey(Key key) => key switch
    {
        Key.Up => TerminalKey.Up,
        Key.Down => TerminalKey.Down,
        Key.Left => TerminalKey.Left,
        Key.Right => TerminalKey.Right,
        Key.Home => TerminalKey.Home,
        Key.End => TerminalKey.End,
        Key.PageUp => TerminalKey.PageUp,
        Key.PageDown => TerminalKey.PageDown,
        Key.Insert => TerminalKey.Insert,
        Key.Delete => TerminalKey.Delete,
        Key.Back => TerminalKey.Backspace,
        Key.Enter or Key.Return => TerminalKey.Enter,
        Key.Tab => TerminalKey.Tab,
        Key.Escape => TerminalKey.Escape,
        Key.F1 => TerminalKey.F1,
        Key.F2 => TerminalKey.F2,
        Key.F3 => TerminalKey.F3,
        Key.F4 => TerminalKey.F4,
        Key.F5 => TerminalKey.F5,
        Key.F6 => TerminalKey.F6,
        Key.F7 => TerminalKey.F7,
        Key.F8 => TerminalKey.F8,
        Key.F9 => TerminalKey.F9,
        Key.F10 => TerminalKey.F10,
        Key.F11 => TerminalKey.F11,
        Key.F12 => TerminalKey.F12,
        _ => TerminalKey.Unknown,
    };
}
