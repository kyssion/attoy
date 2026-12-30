using Attoy.Core.Identities;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Attoy.App.Services;

namespace Attoy.App.Views;

/// <summary>Shows candidate identities/autofill rules for a detected password prompt; never displays the secret.</summary>
public sealed class AutofillPromptWindow : Window
{
    private readonly IReadOnlyList<AutofillCandidate> _candidates;
    private readonly ListBox _list = new();

    public AutofillPromptWindow(string promptText, IReadOnlyList<AutofillCandidate> candidates)
    {
        _candidates = candidates;
        Title = Localization.TCurrent("autofill.window_title", "自动填充密码提示");
        Width = 480;
        Height = 320;
        MinWidth = 380;
        MinHeight = 240;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var root = new DockPanel { Margin = new Thickness(18) };
        var header = new StackPanel { Spacing = 6 };
        DockPanel.SetDock(header, Dock.Top);
        header.Children.Add(new TextBlock { Text = Localization.TCurrent("autofill.detected", "检测到密码/口令提示"), FontWeight = FontWeight.SemiBold, FontSize = 15 });
        header.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(promptText) ? Localization.TCurrent("autofill.select", "选择要发送的密码身份：") : promptText.Trim(),
            FontFamily = new FontFamily("monospace"),
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.75,
        });
        root.Children.Add(header);
        _list.ItemsSource = _candidates.Select(c => $"{c.Label}    · {c.Source}").ToList();
        _list.SelectedIndex = 0;
        _list.DoubleTapped += (_, _) => Accept();
        _list.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { Accept(); e.Handled = true; }
            else if (e.Key == Key.Escape) Close();
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 10, 0, 0) };
        var send = new Button { Content = Localization.TCurrent("autofill.send", "发送 (Enter)") };
        send.Click += (_, _) => Accept();
        var cancel = new Button { Content = Localization.TCurrent("autofill.cancel", "取消 (Esc)") };
        cancel.Click += (_, _) => Close();
        buttons.Children.Add(send);
        buttons.Children.Add(cancel);
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);
        root.Children.Add(_list);
        Content = root;
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Opened += (_, _) => _list.Focus();
    }

    private void Accept()
    {
        if (_list.SelectedIndex < 0 || _list.SelectedIndex >= _candidates.Count) return;
        Close(_candidates[_list.SelectedIndex]);
    }
}
