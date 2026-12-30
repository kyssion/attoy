using Attoy.Core.History;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Attoy.App.Services;

namespace Attoy.App.Views;

/// <summary>Lists completion candidates for the current terminal input line and inserts the missing suffix.</summary>
public sealed class CommandCompletionWindow : Window
{
    private readonly IReadOnlyList<CompletionCandidate> _candidates;
    private readonly Action<CompletionCandidate> _accept;
    private readonly ListBox _list = new();

    public CommandCompletionWindow(string currentLine, IReadOnlyList<CompletionCandidate> candidates, Action<CompletionCandidate> accept)
    {
        _candidates = candidates;
        _accept = accept;
        Title = Localization.TCurrent("command_completion.window_title", "命令补全");
        Width = 560;
        Height = 360;
        MinWidth = 420;
        MinHeight = 260;
        var root = new DockPanel { Margin = new Thickness(16) };
        var header = new TextBlock
        {
            Text = Localization.FormatCurrent("command_completion.current_format", "当前输入：{0}", string.IsNullOrEmpty(currentLine) ? Localization.TCurrent("command_completion.empty_input", "(空)") : currentLine),
            FontFamily = new FontFamily("monospace"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8),
            Opacity = 0.8,
        };
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        _list.ItemsSource = _candidates.Select(c => Localization.FormatCurrent("command_completion.candidate_format", "{0}    · {1} · 补全：{2}", c.Text, c.Source, c.Suffix)).ToList();
        _list.SelectedIndex = 0;
        _list.DoubleTapped += (_, _) => Accept();
        _list.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { Accept(); e.Handled = true; }
            else if (e.Key == Key.Escape) Close();
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };
        var insert = new Button { Content = Localization.TCurrent("command_completion.insert", "插入补全 (Enter)") };
        insert.Click += (_, _) => Accept();
        var cancel = new Button { Content = Localization.TCurrent("command_completion.cancel", "取消 (Esc)") };
        cancel.Click += (_, _) => Close();
        buttons.Children.Add(insert);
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
        _accept(_candidates[_list.SelectedIndex]);
        Close();
    }
}
