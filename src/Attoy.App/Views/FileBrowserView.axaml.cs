using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Attoy.App.Services;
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
    private EditorWorkspaceWindow? _editorWindow;
    private EditorWorkspaceViewModel? _editorWorkspace;

    public FileBrowserView()
    {
        InitializeComponent();
        DirectoryTree.AddHandler(TreeViewItem.ExpandedEvent, OnTreeItemExpanded);
    }

    private void OnTreeItemExpanded(object? sender, RoutedEventArgs e)
    {
        if (e.Source is TreeViewItem { DataContext: FileTreeNodeViewModel node })
            _ = node.LoadChildrenAsync();
    }

    private async void OnTreeDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (Browser is not { } vm || DirectoryTree.SelectedItem is not FileTreeNodeViewModel node || node.IsPlaceholder) return;
        await vm.NavigateToTreeNodeAsync(node);
    }

    private async void OnCopyError(object? sender, RoutedEventArgs e)
    {
        if (Browser is not { } vm || string.IsNullOrWhiteSpace(vm.ErrorMessage)) return;
        var text = string.IsNullOrWhiteSpace(vm.ErrorDetail)
            ? vm.ErrorMessage
            : vm.ErrorMessage + Environment.NewLine + vm.ErrorDetail;
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null) return;
        try
        {
            await clipboard.SetTextAsync(text);
            vm.StatusMessage = Localization.TCurrent("i18n.view.file_browser_error_details_copied");
        }
        catch (Exception) { }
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
        if (TopLevel.GetTopLevel(this)?.StorageProvider is { } storage)
        {
            var localPaths = LocalFileDrag.ResolvePaths(vm.Backend, vm.GetSelectedEntries().Select(item => item.Entry));
            foreach (var path in localPaths)
            {
                try
                {
                    IStorageItem? item = Directory.Exists(path)
                        ? await storage.TryGetFolderFromPathAsync(path)
                        : await storage.TryGetFileFromPathAsync(path);
                    if (item is not null) transfer.Add(DataTransferItem.CreateFile(item));
                }
                catch (Exception) { }
            }
        }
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

    private async void OnBreadcrumbClick(object? sender, RoutedEventArgs e)
    {
        if (Browser is not { } vm || sender is not Control { DataContext: FileBreadcrumb segment }) return;
        await vm.NavigateBreadcrumbAsync(segment);
    }

    private async void OnAddBookmark(object? sender, RoutedEventArgs e)
    {
        if (Browser is not { } vm || TopLevel.GetTopLevel(this) is not Window owner) return;
        var defaultName = System.IO.Path.GetFileName(vm.CurrentPath.TrimEnd('/', '\\'));
        if (string.IsNullOrWhiteSpace(defaultName) || defaultName is "." or "/") defaultName = Localization.TCurrent("i18n.view.file_browser_default_bookmark_name");
        var dialog = new TextInputDialog(Localization.TCurrent("i18n.view.file_browser_bookmark_name_prompt"), defaultName);
        var name = await dialog.ShowDialog<string?>(owner);
        if (!string.IsNullOrWhiteSpace(name)) vm.AddCurrentBookmark(name);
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
        else if (ImagePreviewService.LooksLikeImageName(entry.Name)) await OpenImagePreviewAsync(vm, entry);
        else await OpenEditorsAsync(vm, [entry]);
    }

    private async void OnEdit(object? sender, RoutedEventArgs e)
    {
        if (Browser is not { } vm) return;
        var files = vm.GetSelectedEntries().Where(item => !item.IsDirectory).ToList();
        if (files.Count == 0) return;
        if (files.Count == 1 && ImagePreviewService.LooksLikeImageName(files[0].Name))
        {
            await OpenImagePreviewAsync(vm, files[0]);
            return;
        }
        await OpenEditorsAsync(vm, files);
    }

    private async Task OpenImagePreviewAsync(FileBrowserViewModel browser, FileEntryItem entry)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var preview = new ImagePreviewViewModel(browser.Backend, entry.Entry);
        var previewWindow = new ImagePreviewWindow { DataContext = preview };
        previewWindow.Opened += async (_, _) => await preview.LoadAsync();
        await previewWindow.ShowDialog(owner);
        await browser.RefreshCommand.ExecuteAsync(null);
    }

    private async Task OpenEditorsAsync(FileBrowserViewModel browser, IReadOnlyList<FileEntryItem> entries)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var editable = entries.Where(entry => !ImagePreviewService.LooksLikeImageName(entry.Name)).ToList();
        if (editable.Count == 0)
        {
            if (entries.Count > 0) await OpenImagePreviewAsync(browser, entries[0]);
            return;
        }
        if (_editorWindow is { IsVisible: true } && _editorWorkspace is { } existing)
        {
            existing.MaxBytes = browser.EditorMaxFileBytes;
            foreach (var entry in editable)
                await existing.AddFileAsync(browser.Backend, entry.Entry);
            _editorWindow.Activate();
            return;
        }
        var workspace = new EditorWorkspaceViewModel(browser.EditorMaxFileBytes);
        var window = new EditorWorkspaceWindow { DataContext = workspace };
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_editorWindow, window))
            {
                _editorWindow = null;
                _editorWorkspace = null;
            }
        };
        _editorWindow = window;
        _editorWorkspace = workspace;
        window.Show(owner);
        foreach (var entry in editable)
            await workspace.AddFileAsync(browser.Backend, entry.Entry);
    }

    private async void OnNewFolder(object? sender, RoutedEventArgs e)
    {
        if (Browser is not { } vm || TopLevel.GetTopLevel(this) is not Window owner) return;
        var dialog = new TextInputDialog(Localization.TCurrent("i18n.view.file_browser_new_directory_prompt"), string.Empty);
        var name = await dialog.ShowDialog<string?>(owner);
        if (!string.IsNullOrWhiteSpace(name)) await vm.CreateDirectoryAsync(name);
    }

    private async void OnNewFile(object? sender, RoutedEventArgs e)
    {
        if (Browser is not { } vm || TopLevel.GetTopLevel(this) is not Window owner) return;
        var dialog = new TextInputDialog(Localization.TCurrent("i18n.view.file_browser_new_file_prompt"), string.Empty);
        var name = await dialog.ShowDialog<string?>(owner);
        if (!string.IsNullOrWhiteSpace(name)) await vm.CreateFileAsync(name);
    }

    private async void OnCompress(object? sender, RoutedEventArgs e)
    {
        if (Browser is not { } vm || TopLevel.GetTopLevel(this) is not Window owner) return;
        var items = vm.GetSelectedEntries();
        if (items.Count == 0)
        {
            vm.ErrorMessage = Localization.TCurrent("i18n.view.file_browser_compress_select_required");
            return;
        }
        var dialog = new TextInputDialog(Localization.TCurrent("i18n.view.file_browser_archive_name_prompt"), items[0].Name + ".tar.gz");
        var name = await dialog.ShowDialog<string?>(owner);
        if (!string.IsNullOrWhiteSpace(name)) await vm.CreateArchiveAsync(name);
    }

    private async void OnExtract(object? sender, RoutedEventArgs e)
    {
        if (Browser is not { } vm || TopLevel.GetTopLevel(this) is not Window owner) return;
        var items = vm.GetSelectedEntries();
        if (items.Count != 1 || items[0].IsDirectory)
        {
            vm.ErrorMessage = Localization.TCurrent("i18n.view.file_browser_extract_select_archive_required");
            return;
        }
        if (!FileArchiveSupport.TryDetectFormat(items[0].Name, out _))
        {
            vm.ErrorMessage = Localization.TCurrent("i18n.view.file_browser_extract_unsupported_format");
            return;
        }
        var dialog = new TextInputDialog(Localization.TCurrent("i18n.view.file_browser_extract_directory_prompt"), FileArchiveSupport.SuggestFolderName(items[0].Name));
        var name = await dialog.ShowDialog<string?>(owner);
        if (!string.IsNullOrWhiteSpace(name)) await vm.ExtractSelectedArchiveAsync(name);
    }

    private async void OnProperties(object? sender, RoutedEventArgs e)
    {
        if (Browser is not { } vm || TopLevel.GetTopLevel(this) is not Window owner) return;
        var entries = vm.GetSelectedEntries().Select(item => item.Entry).ToList();
        if (entries.Count == 0)
        {
            vm.ErrorMessage = Localization.TCurrent("i18n.view.file_browser_properties_select_required");
            return;
        }
        var window = new FilePropertiesWindow
        {
            DataContext = new FilePropertiesViewModel(vm.Backend, entries),
        };
        window.Opened += async (_, _) =>
        {
            if (window.DataContext is FilePropertiesViewModel properties) await properties.LoadAsync();
        };
        await window.ShowDialog(owner);
    }

    private async void OnRename(object? sender, RoutedEventArgs e)
    {
        if (Browser is not { SelectedEntry: { } selected } vm || TopLevel.GetTopLevel(this) is not Window owner)
        {
            if (Browser is { } b) b.StatusMessage = Localization.TCurrent("i18n.view.file_browser_rename_select_required");
            return;
        }
        var dialog = new TextInputDialog(Localization.TCurrent("i18n.view.file_browser_rename_prompt"), selected.Name);
        var name = await dialog.ShowDialog<string?>(owner);
        if (string.IsNullOrWhiteSpace(name)) return;
        if (await vm.RenameSelectedAsync(name)) return;
        if (!vm.HasRenameConflict) return;
        var confirm = new ConfirmDialog(
            Localization.TCurrent("i18n.view.file_browser_rename_conflict_title"),
            Localization.FormatCurrent("i18n.view.file_browser_rename_conflict_message_format", name.Trim()),
            Localization.TCurrent("i18n.view.file_browser_overwrite"),
            Localization.TCurrent("i18n.view.common_cancel"));
        if (await confirm.ShowDialog<bool>(owner))
            await vm.RenameSelectedAsync(name, overwrite: true);
        else
            vm.CancelRenameConflict();
    }

    private async void OnPermissions(object? sender, RoutedEventArgs e)
    {
        if (Browser is not { } vm || vm.GetSelectedEntries().Count == 0) return;
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var current = vm.GetSelectedEntries()[0].Permissions;
        var dialog = new TextInputDialog(Localization.TCurrent("i18n.view.file_browser_permissions_prompt"), current);
        var value = await dialog.ShowDialog<string?>(owner);
        if (!string.IsNullOrWhiteSpace(value)) await vm.ChangePermissionsAsync(value);
    }

    private async void OnOwner(object? sender, RoutedEventArgs e)
    {
        if (Browser is not { } vm || vm.GetSelectedEntries().Count == 0) return;
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var dialog = new TextInputDialog(Localization.TCurrent("i18n.view.file_browser_owner_prompt"), string.Empty);
        var value = await dialog.ShowDialog<string?>(owner);
        if (!string.IsNullOrWhiteSpace(value)) await vm.ChangeOwnerAsync(value);
    }

    private async void OnDelete(object? sender, RoutedEventArgs e)
    {
        if (Browser is not { } vm || vm.GetSelectedEntries() is not { Count: > 0 } items) return;
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        string message;
        if (items.Count > 1)
            message = Localization.FormatCurrent("i18n.view.file_browser_delete_selected_items_confirm_format", items.Count);
        else
        {
            var selected = items[0];
            message = selected.IsDirectory
                ? Localization.FormatCurrent("i18n.view.file_browser_delete_directory_confirm_format", selected.Name)
                : Localization.FormatCurrent("i18n.view.file_browser_delete_file_confirm_format", selected.Name);
        }
        var dialog = new ConfirmDialog(
            Localization.TCurrent("i18n.view.file_browser_delete_confirm_title"),
            message,
            Localization.TCurrent("i18n.view.common_delete"),
            Localization.TCurrent("i18n.view.common_cancel"));
        if (await dialog.ShowDialog<bool>(owner)) await vm.DeleteSelectedAsync();
    }

    private async void OnForceDelete(object? sender, RoutedEventArgs e)
    {
        if (Browser is not { } vm || vm.GetSelectedEntries() is not { Count: > 0 } items || TopLevel.GetTopLevel(this) is not Window owner) return;
        var message = items.Count > 1
            ? Localization.FormatCurrent("i18n.view.file_browser_force_delete_selected_items_confirm_format", items.Count)
            : items[0].IsDirectory
                ? Localization.FormatCurrent("i18n.view.file_browser_force_delete_directory_confirm_format", items[0].Name)
                : Localization.FormatCurrent("i18n.view.file_browser_force_delete_file_confirm_format", items[0].Name);
        var dialog = new ConfirmDialog(
            Localization.TCurrent("i18n.view.file_browser_force_delete_confirm_title"),
            message,
            Localization.TCurrent("i18n.view.file_browser_force_delete"),
            Localization.TCurrent("i18n.view.common_cancel"));
        if (await dialog.ShowDialog<bool>(owner)) await vm.DeleteSelectedAsync(force: true);
    }
}
