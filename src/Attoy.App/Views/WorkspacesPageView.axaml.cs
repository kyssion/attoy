using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Attoy.App.ViewModels;

namespace Attoy.App.Views;

public partial class WorkspacesPageView : UserControl
{
    private static readonly DataFormat<WorkspaceListItem> TemplateDragFormat =
        DataFormat.CreateInProcessFormat<WorkspaceListItem>("attoy-workspace-template");
    private WorkspaceListItem? _pointerItem;
    private Point _pressPoint;
    private PointerPressedEventArgs? _pressArgs;
    private bool _dragStarted;

    public WorkspacesPageView()
    {
        InitializeComponent();
    }

    private WorkspacesPageViewModel? Page => DataContext as WorkspacesPageViewModel;

    private void OnTemplatePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control { DataContext: WorkspaceListItem item })
        {
            _pointerItem = item;
            _pressPoint = e.GetPosition(this);
            _pressArgs = e;
            _dragStarted = false;
        }
    }

    private async void OnTemplatePointerMoved(object? sender, PointerEventArgs e)
    {
        if (_pointerItem is null || _dragStarted) return;
        var point = e.GetPosition(this);
        if (Math.Abs(point.X - _pressPoint.X) < 8 && Math.Abs(point.Y - _pressPoint.Y) < 8) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _dragStarted = true;
        var data = new DataTransfer();
        data.Add(DataTransferItem.Create(TemplateDragFormat, _pointerItem));
        try
        {
            if (_pressArgs is not null)
                await DragDrop.DoDragDropAsync(_pressArgs, data, DragDropEffects.Move);
        }
        catch (Exception) { }
        _dragStarted = false;
        _pointerItem = null;
        _pressArgs = null;
    }

    private void OnTemplatePointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_dragStarted) return;
        _pointerItem = null;
        _pressArgs = null;
    }

    private void OnTemplateDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.DataTransfer.Contains(TemplateDragFormat) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnTemplateDrop(object? sender, DragEventArgs e)
    {
        if (e.DataTransfer.TryGetValue(TemplateDragFormat) is not { } dragged || Page is not { } page) return;
        var target = (e.Source as Control)?.DataContext as WorkspaceListItem ?? page.SelectedTemplate;
        if (target is null || ReferenceEquals(target, dragged)) return;
        page.MoveTemplate(dragged, target);
        e.Handled = true;
    }
}
