using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Attoy.App.Services;

namespace Attoy.App.Views;

/// <summary>Independent window hosting a side panel; closing re-docks the panel so no state is lost.</summary>
public sealed class DetachedPanelWindow : Window
{
    public DetachedPanelWindow(string title, object content, Action redock)
    {
        Title = title;
        Width = 520;
        Height = 680;
        MinWidth = 360;
        MinHeight = 320;
        var root = new DockPanel();
        var bar = new Border
        {
            Padding = new Thickness(10, 6),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children =
                {
                    new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center },
                    new Button { Content = Localization.TCurrent("detached.redock", "返回停靠"), Padding = new Thickness(8, 2) },
                },
            },
        };
        DockPanel.SetDock(bar, Dock.Top);
        ((Button)((StackPanel)bar.Child!).Children[1]).Click += (_, _) => redock();
        Point dragStart = default;
        var dragging = false;
        bar.PointerPressed += (_, e) =>
        {
            dragStart = e.GetPosition(this);
            dragging = true;
            e.Pointer.Capture(bar);
        };
        bar.PointerReleased += (_, e) =>
        {
            if (!dragging) return;
            dragging = false;
            try { e.Pointer.Capture(null); } catch (Exception) { }
            var position = e.GetPosition(this);
            if (Attoy.App.Services.PanelDragGestures.ShouldRedock(dragStart.X, dragStart.Y, position.X, position.Y, Bounds.Width, Bounds.Height))
            {
                redock();
                Close();
            }
        };
        bar.PointerCaptureLost += (_, _) => dragging = false;
        var host = new SidePanelHost { DataContext = content };
        root.Children.Add(bar);
        root.Children.Add(host);
        Content = root;
    }
}
