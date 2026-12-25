using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Avalonia.Input;
using Avalonia.Interactivity;
using Attoy.App.ViewModels;

namespace Attoy.App.Views;

public partial class FileBrowserView : UserControl
{
    private static readonly DataFormat<string> FileDragFormat =
        DataFormat.CreateInProcessFormat<string>("attoy-file-drag");
    private FileEntryItem? _dragItem;
    private PointerPressedEventArgs? _pressArgs;
    private Point _pressPoint;
    private bool _dragging;
    private bool _syncingSelection;

    public FileBrowserView()
    {
        InitializeComponent();
    }

    private FileBrowserViewModel? Browser => DataContext as FileBrowserViewModel;

    private void OnEntriesSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncingSelection || Browser is not { } vm || sender is not ListBox list) return;
        _syncingSelection = true;
        try
        {
            vm.SetSelectedEntries(list.SelectedItems?.OfType<FileEntryItem>() ?? []);
        }
        finally { _syncingSelection = false; }
    }

    private void OnEntryPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Source is Visual visual && visual.GetSelfAndVisualAncestors().OfType<Control>()
                .Select(control => control.DataContext).OfType<FileEntryItem>().FirstOrDefault() is { } item)
        {
            _dragItem = item;
            _pressArgs = e;
            _pressPoint = e.GetPosition(this);
            _dragging = false;
        }
    }

    private async void OnEntryPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragItem is null || _dragging || Browser is not { } vm || _pressArgs is null) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var point = e.GetPosition(this);
        if (Math.Abs(point.X - _pressPoint.X) < 8 && Math.Abs(point.Y - _pressPoint.Y) < 8) return;
        _dragging = true;
        if (!vm.GetSelectedEntries().Contains(_dragItem))
            vm.SetSelectedEntries([_dragItem]);
        vm.CopySelected(cut: false);
        var transfer = new DataTransfer();
        transfer.Add(DataTransferItem.Create(FileDragFormat, "copy"));
        try { await DragDrop.DoDragDropAsync(_pressArgs, transfer, DragDropEffects.Copy); }
        catch (Exception) { }
        _dragging = false;
        _dragItem = null;
        _pressArgs = null;
    }

    private void OnEntryPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_dragging) return;
        _dragItem = null;
        _pressArgs = null;
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.DataTransfer.Contains(FileDragFormat) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        if (!e.DataTransfer.Contains(FileDragFormat) || Browser is not { } vm) return;
        var targetDirectory = vm.CurrentPath;
        if (e.Source is Visual visual)
        {
            var target = visual.GetSelfAndVisualAncestors().OfType<Control>()
                .Select(control => control.DataContext).OfType<FileEntryItem>()
                .FirstOrDefault();
            if (target is { IsDirectory: true }) targetDirectory = target.Entry.FullPath;
        }
        e.Handled = true;
        await vm.PasteIntoDirectoryAsync(targetDirectory);
    }

    private async void OnPathKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Browser is not { } vm) return;
        e.Handled = true;
        await vm.NavigateAsync(vm.PathInput);
    }

    private async void OnEntryDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (Browser is not { SelectedEntry: { } entry } vm) return;
        if (vm.IsShowingSearchResults)
        {
            await vm.OpenSelectedResultAsync();
            return;
        }
        if (entry.IsDirectory) await vm.NavigateAsync(entry.Entry.FullPath);
        else await OpenEditorAsync(vm, entry);
    }

    private async void OnEdit(object? sender, RoutedEventArgs e)
    {
        if (Browser is not { SelectedEntry: { } entry } vm || entry.IsDirectory) return;
        await OpenEditorAsync(vm, entry);
    }

    private async Task OpenEditorAsync(FileBrowserViewModel browser, FileEntryItem entry)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var editor = new FileEditorViewModel(browser.Backend, entry.Entry);
        await editor.LoadAsync();
        var window = new FileEditorWindow { DataContext = editor };
        await window.ShowDialog(owner);
        await browser.RefreshCommand.ExecuteAsync(null);
    }

    private async void OnNewFolder(object? sender, RoutedEventArgs e)
    {
        if (Browser is not { } vm || TopLevel.GetTopLevel(this) is not Window owner) return;
        var dialog = new TextInputDialog("新建目录名称", string.Empty);
        var name = await dialog.ShowDialog<string?>(owner);
        if (!string.IsNullOrWhiteSpace(name)) await vm.CreateDirectoryAsync(name);
    }

    private async void OnRename(object? sender, RoutedEventArgs e)
    {
        if (Browser is not { SelectedEntry: { } selected } vm || TopLevel.GetTopLevel(this) is not Window owner)
        {
            if (Browser is { } b) b.StatusMessage = "请先选择要重命名的条目。";
            return;
        }
        var dialog = new TextInputDialog("重命名为", selected.Name);
        var name = await dialog.ShowDialog<string?>(owner);
        if (!string.IsNullOrWhiteSpace(name)) await vm.RenameSelectedAsync(name);
    }

    private async void OnPermissions(object? sender, RoutedEventArgs e)
    {
        if (Browser is not { } vm || vm.GetSelectedEntries().Count == 0) return;
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var current = vm.GetSelectedEntries()[0].Permissions;
        var dialog = new TextInputDialog("权限（rwxr-xr-x 或 0644）", current);
        var value = await dialog.ShowDialog<string?>(owner);
        if (!string.IsNullOrWhiteSpace(value)) await vm.ChangePermissionsAsync(value);
    }

    private async void OnOwner(object? sender, RoutedEventArgs e)
    {
        if (Browser is not { } vm || vm.GetSelectedEntries().Count == 0) return;
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var dialog = new TextInputDialog("属主（uid:gid，可省略其中一项）", string.Empty);
        var value = await dialog.ShowDialog<string?>(owner);
        if (!string.IsNullOrWhiteSpace(value)) await vm.ChangeOwnerAsync(value);
    }

    private async void OnDelete(object? sender, RoutedEventArgs e)
    {
        if (Browser is not { } vm || vm.GetSelectedEntries() is not { Count: > 0 } items) return;
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        string message;
        if (items.Count > 1)
            message = $"确认删除选中的 {items.Count} 项（含目录及其全部内容）？";
        else
        {
            var selected = items[0];
            message = selected.IsDirectory
                ? $"确认删除目录「{selected.Name}」及其全部内容？"
                : $"确认删除文件「{selected.Name}」？";
        }
        var dialog = new ConfirmDialog("删除确认", message, "删除", "取消");
        if (await dialog.ShowDialog<bool>(owner)) await vm.DeleteSelectedAsync();
    }
}
