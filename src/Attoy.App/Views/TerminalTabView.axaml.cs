using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Attoy.App.ViewModels;
using Attoy.App.Services;

namespace Attoy.App.Views;

/// <summary>Renders one workspace tab as a grid of split terminal panes.</summary>
public partial class TerminalTabView : UserControl
{
    private TerminalTabViewModel? _tab;
    private readonly List<(TerminalPaneViewModel Pane, Action Handler)> _paneViewHandlers = [];

    public TerminalTabView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach();
        Unloaded += (_, _) => Detach();
    }

    private void Attach()
    {
        Detach();
        _tab = DataContext as TerminalTabViewModel;
        if (_tab is null) return;
        _tab.Panes.CollectionChanged += OnPanesChanged;
        _tab.PropertyChanged += OnTabPropertyChanged;
        Rebuild();
    }

    private void Detach()
    {
        if (_tab is not null)
        {
            _tab.Panes.CollectionChanged -= OnPanesChanged;
            _tab.PropertyChanged -= OnTabPropertyChanged;
            _tab = null;
        }
        foreach (var (pane, handler) in _paneViewHandlers) pane.ActiveSessionChanged -= handler;
        _paneViewHandlers.Clear();
        Root.Children.Clear();
        Root.ColumnDefinitions.Clear();
        Root.RowDefinitions.Clear();
    }

    private void OnPanesChanged(object? sender, NotifyCollectionChangedEventArgs e) => Rebuild();

    private void OnTabPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TerminalTabViewModel.IsMaximized) or nameof(TerminalTabViewModel.SplitOrientation)
                or nameof(TerminalTabViewModel.Layout) or nameof(TerminalTabViewModel.GridColumns))
            Rebuild();
    }

    private void Rebuild()
    {
        foreach (var (pane, handler) in _paneViewHandlers) pane.ActiveSessionChanged -= handler;
        _paneViewHandlers.Clear();
        Root.Children.Clear();
        Root.ColumnDefinitions.Clear();
        Root.RowDefinitions.Clear();
        if (_tab is null) return;
        var panes = _tab.IsMaximized && _tab.ActivePane is not null
            ? new List<TerminalPaneViewModel> { _tab.ActivePane }
            : _tab.Panes.ToList();
        if (panes.Count == 0) return;
        if (_tab.Layout != TerminalPaneLayout.Automatic)
        {
            RebuildCustom(panes);
            return;
        }
        var columnRatio = Math.Clamp(_tab.ColumnRatio, 0.1, 0.9);
        var rowRatio = Math.Clamp(_tab.RowRatio, 0.1, 0.9);
        var columns = panes.Count == 1 ? 1 : 2;
        var rows = panes.Count <= 2 && _tab.SplitOrientation == SplitOrientation.Columns ? 1
            : panes.Count <= 1 ? 1
            : 2;
        if (panes.Count == 2 && _tab.SplitOrientation == SplitOrientation.Columns) rows = 1;
        if (panes.Count == 2 && _tab.SplitOrientation == SplitOrientation.Rows) { columns = 1; rows = 2; }

        if (columns == 1)
        {
            Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }
        else
        {
            Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(columnRatio, GridUnitType.Star) });
            Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5, GridUnitType.Pixel) });
            Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - columnRatio, GridUnitType.Star) });
        }
        if (rows == 1)
        {
            Root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        }
        else
        {
            Root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(rowRatio, GridUnitType.Star) });
            Root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(5, GridUnitType.Pixel) });
            Root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1 - rowRatio, GridUnitType.Star) });
        }

        for (var i = 0; i < panes.Count; i++)
        {
            var pane = panes[i];
            int column, row;
            if (columns == 1) column = 0;
            else if (panes.Count == 2 || i < 2) column = i % 2 == 0 ? 0 : 2;
            else column = 0;
            row = rows == 1 ? 0 : (panes.Count == 2 || i < 2 ? 0 : 2);
            var host = CreatePaneView(pane);
            Grid.SetColumn(host, column);
            Grid.SetRow(host, row);
            if (panes.Count == 3 && i == 2)
                Grid.SetColumnSpan(host, 3);
            Root.Children.Add(host);
        }

        if (columns == 2 && panes.Count > 1)
        {
            var splitter = new GridSplitter
            {
                Background = new SolidColorBrush(Color.FromArgb(40, 128, 128, 128)),
                ResizeDirection = GridResizeDirection.Columns,
                ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            };
            Grid.SetColumn(splitter, 1);
            Grid.SetRow(splitter, 0);
            if (panes.Count >= 4) Grid.SetRowSpan(splitter, 3);
            splitter.PointerReleased += (_, _) =>
            {
                if (_tab is null) return;
                var left = Root.ColumnDefinitions[0].ActualWidth;
                var right = Root.ColumnDefinitions[2].ActualWidth;
                if (left + right > 0) _tab.ColumnRatio = Math.Clamp(left / (left + right), 0.1, 0.9);
            };
            Root.Children.Add(splitter);
        }
        if (rows == 2)
        {
            var splitter = new GridSplitter
            {
                Background = new SolidColorBrush(Color.FromArgb(40, 128, 128, 128)),
                ResizeDirection = GridResizeDirection.Rows,
                ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            };
            Grid.SetColumn(splitter, 0);
            Grid.SetRow(splitter, 1);
            if (columns == 2) Grid.SetColumnSpan(splitter, 3);
            splitter.PointerReleased += (_, _) =>
            {
                if (_tab is null) return;
                var top = Root.RowDefinitions[0].ActualHeight;
                var bottom = Root.RowDefinitions[2].ActualHeight;
                if (top + bottom > 0) _tab.RowRatio = Math.Clamp(top / (top + bottom), 0.1, 0.9);
            };
            Root.Children.Add(splitter);
        }
    }

    private void RebuildCustom(List<TerminalPaneViewModel> panes)
    {
        if (_tab is null) return;
        if (panes.Count == 1)
        {
            AddStarColumns(1);
            AddStarRows(1);
            Root.Children.Add(CreatePaneView(panes[0]));
            return;
        }
        switch (_tab.Layout)
        {
            case TerminalPaneLayout.SingleColumn:
                AddStarColumns(1);
                AddStarRows(panes.Count);
                for (var i = 0; i < panes.Count; i++)
                {
                    var host = CreatePaneView(panes[i]);
                    Grid.SetColumn(host, 0);
                    Grid.SetRow(host, i);
                    Root.Children.Add(host);
                }
                break;
            case TerminalPaneLayout.Grid:
            {
                var cols = Math.Min(Math.Clamp(_tab.GridColumns, 1, 4), panes.Count);
                var rows = (panes.Count + cols - 1) / cols;
                AddStarColumns(cols);
                AddStarRows(rows);
                for (var i = 0; i < panes.Count; i++)
                {
                    var host = CreatePaneView(panes[i]);
                    Grid.SetColumn(host, i % cols);
                    Grid.SetRow(host, i / cols);
                    Root.Children.Add(host);
                }
                break;
            }
            case TerminalPaneLayout.MainRight:
            {
                var ratio = Math.Clamp(_tab.ColumnRatio, 0.1, 0.9);
                var rightCount = panes.Count - 1;
                Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ratio, GridUnitType.Star) });
                Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5, GridUnitType.Pixel) });
                Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - ratio, GridUnitType.Star) });
                for (var r = 0; r < rightCount; r++)
                    Root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                var main = CreatePaneView(panes[0]);
                Grid.SetColumn(main, 0);
                Grid.SetRow(main, 0);
                Grid.SetRowSpan(main, rightCount);
                Root.Children.Add(main);
                for (var i = 1; i < panes.Count; i++)
                {
                    var host = CreatePaneView(panes[i]);
                    Grid.SetColumn(host, 2);
                    Grid.SetRow(host, i - 1);
                    Root.Children.Add(host);
                }
                var splitter = new GridSplitter
                {
                    Background = new SolidColorBrush(Color.FromArgb(40, 128, 128, 128)),
                    ResizeDirection = GridResizeDirection.Columns,
                    ResizeBehavior = GridResizeBehavior.PreviousAndNext,
                };
                Grid.SetColumn(splitter, 1);
                Grid.SetRow(splitter, 0);
                Grid.SetRowSpan(splitter, rightCount);
                splitter.PointerReleased += (_, _) =>
                {
                    if (_tab is null) return;
                    var left = Root.ColumnDefinitions[0].ActualWidth;
                    var right = Root.ColumnDefinitions[2].ActualWidth;
                    if (left + right > 0) _tab.ColumnRatio = Math.Clamp(left / (left + right), 0.1, 0.9);
                };
                Root.Children.Add(splitter);
                break;
            }
            case TerminalPaneLayout.MainBottom:
            {
                var ratio = Math.Clamp(_tab.RowRatio, 0.1, 0.9);
                var bottomCount = panes.Count - 1;
                var cols = Math.Min(Math.Clamp(_tab.GridColumns, 1, 4), bottomCount);
                var bottomRows = (bottomCount + cols - 1) / cols;
                AddStarColumns(cols);
                Root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(ratio, GridUnitType.Star) });
                Root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(5, GridUnitType.Pixel) });
                for (var r = 0; r < bottomRows; r++)
                    Root.RowDefinitions.Add(new RowDefinition { Height = new GridLength((1 - ratio) / bottomRows, GridUnitType.Star) });
                var main = CreatePaneView(panes[0]);
                Grid.SetColumn(main, 0);
                Grid.SetColumnSpan(main, cols);
                Grid.SetRow(main, 0);
                Root.Children.Add(main);
                for (var i = 1; i < panes.Count; i++)
                {
                    var host = CreatePaneView(panes[i]);
                    Grid.SetColumn(host, (i - 1) % cols);
                    Grid.SetRow(host, 2 + (i - 1) / cols);
                    Root.Children.Add(host);
                }
                var splitter = new GridSplitter
                {
                    Background = new SolidColorBrush(Color.FromArgb(40, 128, 128, 128)),
                    ResizeDirection = GridResizeDirection.Rows,
                    ResizeBehavior = GridResizeBehavior.PreviousAndNext,
                };
                Grid.SetColumn(splitter, 0);
                Grid.SetColumnSpan(splitter, cols);
                Grid.SetRow(splitter, 1);
                splitter.PointerReleased += (_, _) =>
                {
                    if (_tab is null) return;
                    var top = Root.RowDefinitions[0].ActualHeight;
                    var bottom = 0d;
                    for (var r = 2; r < Root.RowDefinitions.Count; r++) bottom += Root.RowDefinitions[r].ActualHeight;
                    if (top + bottom > 0) _tab.RowRatio = Math.Clamp(top / (top + bottom), 0.1, 0.9);
                };
                Root.Children.Add(splitter);
                break;
            }
        }
    }

    private void AddStarColumns(int count)
    {
        for (var i = 0; i < count; i++)
            Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
    }

    private void AddStarRows(int count)
    {
        for (var i = 0; i < count; i++)
            Root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
    }

    private Control CreatePaneView(TerminalPaneViewModel pane)
    {
        var host = new Border { Background = Brushes.Transparent };
        var wrapper = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        var header = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(22, 128, 128, 128)),
            Padding = new Thickness(8, 2),
            Child = BuildPaneHeader(pane),
        };
        var menu = new ContextMenu();
        var renameItem = new MenuItem { Header = Localization.TCurrent("pane.rename_menu", "重命名窗格…") };
        renameItem.Click += (_, _) => _ = RenamePaneAsync(pane);
        menu.Items.Add(renameItem);
        var closeOthers = new MenuItem { Header = Localization.TCurrent("pane.close_others_menu", "关闭其他窗格") };
        closeOthers.Click += (_, _) =>
        {
            if (_tab is not null && TryFindWorkspace() is { } workspace) workspace.CloseOtherPanes(_tab, pane);
        };
        menu.Items.Add(closeOthers);
        var closePane = new MenuItem { Header = Localization.TCurrent("pane.close_menu", "关闭窗格") };
        closePane.Click += (_, _) =>
        {
            if (_tab is not null && TryFindWorkspace() is { } workspace) workspace.ClosePane(_tab, pane);
        };
        menu.Items.Add(closePane);
        header.ContextMenu = menu;
        var view = new TerminalPageView { DataContext = pane.Session };
        Action syncActive = () =>
        {
            if (!ReferenceEquals(view.DataContext, pane.Session)) view.DataContext = pane.Session;
            header.Child = BuildPaneHeader(pane);
        };
        pane.ActiveSessionChanged += syncActive;
        _paneViewHandlers.Add((pane, syncActive));
        Grid.SetRow(view, 1);
        wrapper.Children.Add(header);
        wrapper.Children.Add(view);
        host.Child = wrapper;
        host.AddHandler(PointerPressedEvent, (_, _) =>
        {
            if (_tab is null) return;
            _tab.ActivePane = pane;
            if (TryFindWorkspace() is { } workspace) workspace.SelectPaneSession(_tab, pane, pane.Session);
        }, RoutingStrategies.Tunnel);
        return host;
    }

    private Control BuildPaneHeader(TerminalPaneViewModel pane)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        if (pane.Sessions.Count <= 1)
        {
            var title = new TextBlock
            {
                Text = pane.Title,
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Opacity = 0.75,
            };
            title.SetValue(ToolTip.TipProperty, Localization.TCurrent("pane.double_click_rename_tip", "双击重命名窗格"));
            title.PointerPressed += (_, args) =>
            {
                if (args.ClickCount >= 2)
                {
                    _ = RenamePaneAsync(pane);
                    args.Handled = true;
                }
            };
            left.Children.Add(title);
        }
        else
        {
            foreach (var session in pane.Sessions.ToList())
            {
                var captured = session;
                var button = new Button
                {
                    Content = string.IsNullOrWhiteSpace(session.Title) ? Localization.TCurrent("pane.default_terminal", "终端") : session.Title,
                    FontSize = 10,
                    Padding = new Thickness(5, 1),
                    FontWeight = ReferenceEquals(session, pane.Session) ? FontWeight.SemiBold : FontWeight.Normal,
                    Background = ReferenceEquals(session, pane.Session)
                        ? new SolidColorBrush(Color.FromArgb(40, 37, 99, 235))
                        : Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    MaxWidth = 140,
                };
                button.SetValue(ToolTip.TipProperty, session.Subtitle);
                AutomationProperties.SetName(button, button.Content as string ?? string.Empty);
                button.Click += (_, args) =>
                {
                    args.Handled = true;
                    if (_tab is not null && TryFindWorkspace() is { } workspace)
                        workspace.SelectPaneSession(_tab, pane, captured);
                };
                left.Children.Add(button);
            }
        }
        var add = new Button
        {
            Content = "＋",
            FontSize = 10,
            Padding = new Thickness(4, 0),
            MinWidth = 20,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
        };
        add.SetValue(ToolTip.TipProperty, Localization.TCurrent("pane.new_tab_tip", "窗格内新标签（复制当前会话）"));
        AutomationProperties.SetName(add, Localization.TCurrent("pane.new_tab_tip", "窗格内新标签（复制当前会话）"));
        add.Click += (_, args) =>
        {
            args.Handled = true;
            if (_tab is not null && TryFindWorkspace() is { } workspace)
                workspace.DuplicatePaneSession(_tab, pane);
        };
        left.Children.Add(add);
        var headerScroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = left,
        };
        grid.Children.Add(headerScroll);

        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        Button ToolButton(string content, string tip, Action action)
        {
            var button = new Button
            {
                Content = content,
                Padding = new Thickness(4, 0),
                MinWidth = 20,
                FontSize = 10,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
            };
            button.SetValue(ToolTip.TipProperty, tip);
            AutomationProperties.SetName(button, tip);
            button.Click += (_, args) => { args.Handled = true; action(); };
            return button;
        }
        tools.Children.Add(ToolButton("◫", Localization.TCurrent("pane.split_columns_tip", "左右分屏当前窗格"), () =>
        {
            if (_tab is null || TryFindWorkspace() is not { } workspace) return;
            _tab.ActivePane = pane;
            workspace.SelectedTab = _tab;
            workspace.SplitSelected(SplitOrientation.Columns);
        }));
        tools.Children.Add(ToolButton("⬒", Localization.TCurrent("pane.split_rows_tip", "上下分屏当前窗格"), () =>
        {
            if (_tab is null || TryFindWorkspace() is not { } workspace) return;
            _tab.ActivePane = pane;
            workspace.SelectedTab = _tab;
            workspace.SplitSelected(SplitOrientation.Rows);
        }));
        tools.Children.Add(ToolButton("⤢", Localization.TCurrent("pane.maximize_tip", "最大化/还原当前窗格"), () =>
        {
            if (_tab is null) return;
            _tab.ActivePane = pane;
            _tab.IsMaximized = !_tab.IsMaximized;
        }));
        tools.Children.Add(ToolButton("✎", Localization.TCurrent("pane.rename_tab_tip", "重命名当前窗格标签"), () => _ = RenamePaneAsync(pane)));
        tools.Children.Add(ToolButton("×", pane.Sessions.Count > 1 ? Localization.TCurrent("pane.close_tab_tip", "关闭当前窗格标签") : Localization.TCurrent("pane.close_menu", "关闭窗格"), () =>
        {
            if (_tab is null || TryFindWorkspace() is not { } workspace) return;
            workspace.ClosePaneSession(_tab, pane);
        }));
        Grid.SetColumn(tools, 1);
        grid.Children.Add(tools);
        return grid;
    }

    private async Task RenamePaneAsync(TerminalPaneViewModel pane)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var dialog = new TextInputDialog(Localization.TCurrent("pane.rename_prompt", "重命名窗格（留空恢复默认）"), pane.Session.CustomTitle ?? string.Empty);
        var result = await dialog.ShowDialog<string?>(owner);
        if (result is null) return;
        pane.Session.Rename(result);
        pane.RefreshTitle();
        Rebuild();
    }

    private TerminalWorkspaceViewModel? TryFindWorkspace()
    {
        var current = this.Parent;
        while (current is not null)
        {
            if (current is Control { DataContext: TerminalWorkspaceViewModel workspace }) return workspace;
            current = current.Parent;
        }
        return null;
    }

}
