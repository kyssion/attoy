using Attoy.App.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Attoy.App.Services;

namespace Attoy.App.Views;

/// <summary>Chooses which terminal sessions receive broadcast input; empty selection means all panes in the current tab.</summary>
public sealed class BroadcastTargetsWindow : Window
{
    private readonly List<(TerminalSessionViewModel Session, CheckBox Box)> _items = [];

    public BroadcastTargetsWindow(IReadOnlyList<TerminalTabViewModel> tabs, IReadOnlyList<TerminalSessionViewModel> currentTargets)
    {
        Title = Localization.TCurrent("broadcast.window_title", "广播目标");
        Width = 520;
        Height = 420;
        MinWidth = 420;
        MinHeight = 320;
        var root = new DockPanel { Margin = new Thickness(18) };
        var header = new StackPanel { Spacing = 4 };
        DockPanel.SetDock(header, Dock.Top);
        header.Children.Add(new TextBlock { Text = Localization.TCurrent("broadcast.header", "选择广播输入的目标终端"), FontWeight = FontWeight.SemiBold, FontSize = 15 });
        header.Children.Add(new TextBlock
        {
            Text = Localization.TCurrent("broadcast.hint", "不勾选任何项时，广播到当前标签的全部窗格。"),
            FontSize = 12,
            Opacity = 0.65,
            TextWrapping = TextWrapping.Wrap,
        });
        root.Children.Add(header);
        var panel = new StackPanel { Spacing = 4, Margin = new Thickness(0, 8, 0, 8) };
        foreach (var tab in tabs)
        {
            panel.Children.Add(new TextBlock { Text = tab.TabTitle, FontSize = 12, FontWeight = FontWeight.SemiBold, Opacity = 0.75 });
            foreach (var pane in tab.Panes)
            {
                var session = pane.Session;
                var box = new CheckBox
                {
                    Content = $"{pane.Title} · {(session is SshTerminalViewModel ssh ? $"{ssh.HostUser}@{ssh.HostAddress}" : "本地")}",
                    IsChecked = currentTargets.Count == 0 || currentTargets.Contains(session),
                };
                _items.Add((session, box));
                panel.Children.Add(box);
            }
        }
        var scroll = new ScrollViewer { Content = panel };
        root.Children.Add(scroll);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        var all = new Button { Content = Localization.TCurrent("broadcast.all", "全选") };
        all.Click += (_, _) => { foreach (var item in _items) item.Box.IsChecked = true; };
        var none = new Button { Content = Localization.TCurrent("broadcast.none", "清空") };
        none.Click += (_, _) => { foreach (var item in _items) item.Box.IsChecked = false; };
        var ok = new Button { Content = Localization.TCurrent("broadcast.ok", "确定") };
        ok.Click += (_, _) => Close(_items.Where(i => i.Box.IsChecked == true).Select(i => i.Session).ToList());
        var cancel = new Button { Content = Localization.TCurrent("broadcast.cancel", "取消") };
        cancel.Click += (_, _) => Close(null);
        buttons.Children.Add(all);
        buttons.Children.Add(none);
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);
        Content = root;
    }
}
