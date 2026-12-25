using Attoy.Core.History;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Attoy.App.Views;

/// <summary>Searchable local command history with fill-back / send actions.</summary>
public sealed class CommandHistoryWindow : Window
{
    private readonly CommandHistoryStore _store;
    private readonly Action<string, bool> _send;
    private readonly TextBox _search = new() { PlaceholderText = "搜索命令或来源" };
    private readonly ListBox _list = new();
    private readonly TextBlock _status = new() { FontSize = 12, Opacity = 0.65 };
    private List<CommandHistoryEntry> _entries = [];

    public CommandHistoryWindow(CommandHistoryStore store, Action<string, bool> send)
    {
        _store = store;
        _send = send;
        Title = "命令历史";
        Width = 680;
        Height = 460;
        MinWidth = 480;
        MinHeight = 320;
        var root = new DockPanel { Margin = new Thickness(16) };
        var top = new StackPanel { Spacing = 8 };
        DockPanel.SetDock(top, Dock.Top);
        top.Children.Add(_search);
        root.Children.Add(top);
        _search.TextChanged += (_, _) => Refresh();
        _search.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && _list.SelectedIndex >= 0) { Accept(false); e.Handled = true; }
            else if (e.Key == Key.Down && _entries.Count > 0) { _list.SelectedIndex = Math.Min(_entries.Count - 1, _list.SelectedIndex + 1); e.Handled = true; }
        };
        _list.SelectionChanged += (_, _) => UpdateStatus();
        _list.DoubleTapped += (_, _) => Accept(false);
        _list.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { Accept(false); e.Handled = true; }
            else if (e.Key == Key.Escape) Close();
        };
        var bottom = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };
        var fill = new Button { Content = "回填到当前终端" };
        fill.Click += (_, _) => Accept(false);
        var sendButton = new Button { Content = "发送并回车" };
        sendButton.Click += (_, _) => Accept(true);
        var clear = new Button { Content = "清空历史" };
        clear.Click += (_, _) =>
        {
            _store.Clear();
            Refresh();
            _status.Text = "已清空命令历史。";
        };
        var close = new Button { Content = "关闭" };
        close.Click += (_, _) => Close();
        bottom.Children.Add(fill);
        bottom.Children.Add(sendButton);
        bottom.Children.Add(clear);
        bottom.Children.Add(close);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(bottom);
        _status.Margin = new Thickness(0, 0, 0, 4);
        DockPanel.SetDock(_status, Dock.Bottom);
        root.Children.Add(_status);
        root.Children.Add(_list);
        Content = root;
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Refresh();
    }

    private void Refresh()
    {
        _entries = _store.Search(_search.Text, 500).ToList();
        _list.ItemsSource = _entries.Select(e =>
            $"{e.Command}    · {e.Source} · {e.Timestamp.ToLocalTime():MM-dd HH:mm}").ToList();
        if (_entries.Count > 0 && _list.SelectedIndex < 0) _list.SelectedIndex = 0;
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        _status.Text = $"共 {_entries.Count} 条本地历史（不参与同步/备份）" +
            (_list.SelectedIndex >= 0 && _list.SelectedIndex < _entries.Count ? $" · 当前：{_entries[_list.SelectedIndex].Command}" : string.Empty);
    }

    private void Accept(bool withEnter)
    {
        if (_list.SelectedIndex < 0 || _list.SelectedIndex >= _entries.Count) return;
        _send(_entries[_list.SelectedIndex].Command, withEnter);
        Close();
    }
}
