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
        Title = Localization.TCurrent("input_compat.title");
        Width = 520;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var stack = new StackPanel { Margin = new Thickness(20), Spacing = 12 };
        stack.Children.Add(new TextBlock
        {
            Text = Localization.TCurrent("input_compat.header"),
            FontSize = 16,
            FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap,
        });
        var detail = string.Join("\n", issues.Select(i => Localization.FormatCurrent("i18n.view.input_compat_issue_detail_format", i.Name, i.CodePoint, i.Replacement)));
        stack.Children.Add(new TextBlock { Text = detail, TextWrapping = TextWrapping.Wrap, Opacity = 0.8 });
        stack.Children.Add(new TextBlock
        {
            Text = Localization.FormatCurrent("input_compat.input_format", text.Replace("\u3000", "␣")),
            TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily("monospace"),
            Opacity = 0.7,
        });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var cancel = new Button { Content = Localization.TCurrent("input_compat.cancel") };
        cancel.Click += (_, _) => Close(InputCompatibilityChoice.Cancel);
        var keep = new Button { Content = Localization.TCurrent("input_compat.keep") };
        keep.Click += (_, _) => Close(InputCompatibilityChoice.KeepOriginal);
        var ascii = new Button { Content = Localization.TCurrent("input_compat.ascii") };
        ascii.Click += (_, _) => Close(InputCompatibilityChoice.UseAscii);
        buttons.Children.Add(cancel);
        buttons.Children.Add(keep);
        buttons.Children.Add(ascii);
        stack.Children.Add(buttons);
        Content = stack;
        Opened += (_, _) => ascii.Focus();
    }
}
