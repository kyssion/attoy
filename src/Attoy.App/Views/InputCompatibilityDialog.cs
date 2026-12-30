using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Attoy.Terminal;
using Attoy.App.Services;

namespace Attoy.App.Views;

/// <summary>Asks how to send input containing fullwidth punctuation/smart quotes.</summary>
public sealed class InputCompatibilityDialog : Window
{
    public InputCompatibilityDialog(string text, IReadOnlyList<InputCompatibilityIssue> issues)
    {
        Title = Localization.TCurrent("input_compat.title", "输入兼容性检查");
        Width = 520;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var stack = new StackPanel { Margin = new Thickness(20), Spacing = 12 };
        stack.Children.Add(new TextBlock
        {
            Text = Localization.TCurrent("input_compat.header", "检测到可能导致命令失败的全角字符或智能引号"),
            FontSize = 16,
            FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap,
        });
        var detail = string.Join("\n", issues.Select(i => $"· {i.Name} U+{i.CodePoint:X4} → 建议替换为 ASCII “{i.Replacement}”"));
        stack.Children.Add(new TextBlock { Text = detail, TextWrapping = TextWrapping.Wrap, Opacity = 0.8 });
        stack.Children.Add(new TextBlock
        {
            Text = Localization.FormatCurrent("input_compat.input_format", "输入：{0}", text.Replace("\u3000", "␣")),
            TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily("monospace"),
            Opacity = 0.7,
        });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var cancel = new Button { Content = Localization.TCurrent("input_compat.cancel", "取消") };
        cancel.Click += (_, _) => Close(InputCompatibilityChoice.Cancel);
        var keep = new Button { Content = Localization.TCurrent("input_compat.keep", "保留原样") };
        keep.Click += (_, _) => Close(InputCompatibilityChoice.KeepOriginal);
        var ascii = new Button { Content = Localization.TCurrent("input_compat.ascii", "改用 ASCII") };
        ascii.Click += (_, _) => Close(InputCompatibilityChoice.UseAscii);
        buttons.Children.Add(cancel);
        buttons.Children.Add(keep);
        buttons.Children.Add(ascii);
        stack.Children.Add(buttons);
        Content = stack;
        Opened += (_, _) => ascii.Focus();
    }
}
