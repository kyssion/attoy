using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Attoy.App.ViewModels;

namespace Attoy.App.Views;

/// <summary>Renders one workspace tab as a grid of split terminal panes.</summary>
public partial class TerminalTabView : UserControl
{
    private TerminalTabViewModel? _tab;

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
        Root.Children.Clear();
        Root.ColumnDefinitions.Clear();
        Root.RowDefinitions.Clear();
    }

    private void OnPanesChanged(object? sender, NotifyCollectionChangedEventArgs e) => Rebuild();

    private void OnTabPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TerminalTabViewModel.IsMaximized) or nameof(TerminalTabViewModel.SplitOrientation))
            Rebuild();
    }

    private void Rebuild()
    {
        Root.Children.Clear();
        Root.ColumnDefinitions.Clear();
        Root.RowDefinitions.Clear();
        if (_tab is null) return;
        var panes = _tab.IsMaximized && _tab.ActivePane is not null
            ? new List<TerminalPaneViewModel> { _tab.ActivePane }
            : _tab.Panes.ToList();
        if (panes.Count == 0) return;

        int columns;
        int rows;
        var useSplitter = false;
        if (panes.Count == 1)
        {
            columns = 1;
            rows = 1;
        }
        else if (panes.Count == 2 && _tab.SplitOrientation == SplitOrientation.Columns)
        {
            columns = 2;
            rows = 1;
            useSplitter = true;
            Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5, GridUnitType.Pixel) });
            Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        }
        else if (panes.Count == 2 && _tab.SplitOrientation == SplitOrientation.Rows)
        {
            columns = 1;
            rows = 2;
            useSplitter = true;
            Root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            Root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(5, GridUnitType.Pixel) });
            Root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }
        else
        {
            columns = 2;
            rows = (int)Math.Ceiling(panes.Count / 2.0);
            for (var c = 0; c < columns; c++)
                Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (var r = 0; r < rows; r++)
                Root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        }

        for (var i = 0; i < panes.Count; i++)
        {
            var pane = panes[i];
            int column;
            int row;
            if (useSplitter)
            {
                if (_tab.SplitOrientation == SplitOrientation.Columns) { column = i == 0 ? 0 : 2; row = 0; }
                else { column = 0; row = i == 0 ? 0 : 2; }
            }
            else
            {
                column = i % columns;
                row = i / columns;
            }
            var host = new Border { Background = Brushes.Transparent };
            var wrapper = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
            var header = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(22, 128, 128, 128)),
                Padding = new Thickness(8, 2),
                Child = BuildPaneHeader(pane),
            };
            var view = new TerminalPageView { DataContext = pane.Session };
            Grid.SetRow(view, 1);
            wrapper.Children.Add(header);
            wrapper.Children.Add(view);
            host.Child = wrapper;
            host.AddHandler(PointerPressedEvent, (_, _) => _tab.ActivePane = pane, RoutingStrategies.Tunnel);
            Grid.SetColumn(host, column);
            Grid.SetRow(host, row);
            Root.Children.Add(host);
        }

        if (useSplitter)
        {
            var splitter = new GridSplitter
            {
                Background = new SolidColorBrush(Color.FromArgb(40, 128, 128, 128)),
                ResizeDirection = _tab.SplitOrientation == SplitOrientation.Columns
                    ? GridResizeDirection.Columns
                    : GridResizeDirection.Rows,
            };
            if (_tab.SplitOrientation == SplitOrientation.Columns)
            {
                Grid.SetColumn(splitter, 1);
                Grid.SetRow(splitter, 0);
            }
            else
            {
                Grid.SetColumn(splitter, 0);
                Grid.SetRow(splitter, 1);
            }
            Root.Children.Add(splitter);
        }
    }

    private Control BuildPaneHeader(TerminalPaneViewModel pane)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
        var title = new TextBlock
        {
            Text = pane.Title,
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Opacity = 0.75,
        };
        var tip = new ToolTip { Content = "双击重命名窗格" };
        title.SetValue(ToolTip.TipProperty, "双击重命名窗格");
        grid.Children.Add(title);
        title.PointerPressed += (_, args) =>
        {
            if (args.ClickCount >= 2)
            {
                _ = RenamePaneAsync(pane);
                args.Handled = true;
            }
        };
        if (_tab is not null && _tab.Panes.Count > 1)
        {
            var close = new Button
            {
                Content = "×",
                Padding = new Thickness(5, 0),
                MinWidth = 20,
                FontSize = 11,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Tag = pane,
            };
            close.Click += (_, args) =>
            {
                args.Handled = true;
                if (DataContext is TerminalTabViewModel tab && TopLevel.GetTopLevel(this) is Window)
                {
                    // Workspace close is exposed via the visual ancestor binding when available.
                    if (TryFindWorkspace() is { } workspace) workspace.ClosePane(tab, pane);
                }
            };
            Grid.SetColumn(close, 2);
            grid.Children.Add(close);
        }
        return grid;
    }

    private async Task RenamePaneAsync(TerminalPaneViewModel pane)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var dialog = new TextInputDialog("重命名窗格（留空恢复默认）", pane.Session.CustomTitle ?? string.Empty);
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
