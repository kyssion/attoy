using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Attoy.App.Services;

namespace Attoy.App.Views;

/// <summary>Unified color selection dialog with presets and validated #RRGGBB input.</summary>
public sealed class ColorPickerDialog : Window
{
    public static readonly IReadOnlyList<string> Presets =
    [
        "#000000", "#FFFFFF", "#EF4444", "#F97316", "#F59E0B", "#EAB308", "#84CC16", "#22C55E",
        "#10B981", "#14B8A6", "#06B6D4", "#0EA5E9", "#3B82F6", "#6366F1", "#8B5CF6", "#A855F7",
        "#D946EF", "#EC4899", "#F43F5E", "#64748B", "#0F172A", "#1E293B", "#334155", "#475569",
    ];

    private readonly TextBox _hex;
    private readonly Border _preview;
    private readonly TextBlock _error;

    public ColorPickerDialog(string title, string initialColor)
    {
        Title = title;
        Width = 420;
        Height = 380;
        MinWidth = 360;
        MinHeight = 340;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Cycle);
        _hex = new TextBox { Text = Normalize(initialColor), PlaceholderText = "#RRGGBB" };
        _preview = new Border { Height = 42, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), BorderBrush = Brushes.Gray };
        _error = new TextBlock { FontSize = 11, Foreground = Brushes.Crimson, TextWrapping = TextWrapping.Wrap };
        var root = new DockPanel { Margin = new Thickness(16) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        var ok = new Button { Content = Localization.TCurrent("color_picker.ok", "确定"), IsDefault = true, MinWidth = 72 };
        var cancel = new Button { Content = Localization.TCurrent("color_picker.cancel", "取消"), IsCancel = true, MinWidth = 72 };
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);
        var top = new StackPanel { Spacing = 8 };
        DockPanel.SetDock(top, Dock.Top);
        top.Children.Add(new TextBlock { Text = Localization.TCurrent("color_picker.presets", "预设颜色"), FontSize = 12, Opacity = 0.65 });
        var wrap = new WrapPanel();
        foreach (var preset in Presets)
        {
            var swatch = new Button
            {
                Width = 28,
                Height = 28,
                Margin = new Thickness(2),
                Padding = new Thickness(0),
                Background = new SolidColorBrush(Color.Parse(preset)),
                BorderBrush = Brushes.Gray,
                BorderThickness = new Thickness(1),
                Tag = preset,
            };
            var captured = preset;
            swatch.Click += (_, _) => _hex.Text = captured;
            ToolTip.SetTip(swatch, preset);
            wrap.Children.Add(swatch);
        }
        top.Children.Add(wrap);
        top.Children.Add(_preview);
        var hexRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        hexRow.Children.Add(new TextBlock { Text = Localization.TCurrent("color_picker.hex", "十六进制"), VerticalAlignment = VerticalAlignment.Center });
        hexRow.Children.Add(_hex);
        top.Children.Add(hexRow);
        top.Children.Add(_error);
        root.Children.Add(top);
        Content = root;
        _hex.TextChanged += (_, _) => UpdatePreview();
        ok.Click += (_, _) => Accept();
        cancel.Click += (_, _) => Close(null);
        _hex.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Accept(); e.Handled = true; } };
        UpdatePreview();
        Opened += (_, _) => { _hex.Focus(); _hex.SelectAll(); };
    }

    private void UpdatePreview()
    {
        var text = (_hex.Text ?? string.Empty).Trim();
        if (TryParseHex(text, out var color))
        {
            _preview.Background = new SolidColorBrush(color);
            _error.Text = string.Empty;
        }
        else
        {
            _preview.Background = Brushes.Transparent;
            _error.Text = Localization.TCurrent("color_picker.invalid", "请输入 #RRGGBB 形式的颜色。");
        }
    }

    private void Accept()
    {
        var text = (_hex.Text ?? string.Empty).Trim();
        if (!TryParseHex(text, out _)) { _error.Text = Localization.TCurrent("color_picker.invalid", "请输入 #RRGGBB 形式的颜色。"); return; }
        Close(text.ToUpperInvariant());
    }

    public static string Normalize(string? color)
    {
        var text = (color ?? string.Empty).Trim();
        if (TryParseHex(text, out var parsed)) return $"#{parsed.R:X2}{parsed.G:X2}{parsed.B:X2}";
        return "#000000";
    }

    public static bool TryParseHex(string? text, out Color color)
    {
        color = default;
        var value = (text ?? string.Empty).Trim();
        if (value.Length == 0 || value[0] != '#') value = "#" + value;
        if (value.Length != 7) return false;
        try { color = Color.Parse(value); return true; }
        catch (FormatException) { return false; }
    }
}
