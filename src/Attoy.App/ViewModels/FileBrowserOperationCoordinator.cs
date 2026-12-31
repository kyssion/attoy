using Attoy.App.Services;
using Attoy.Remote;

namespace Attoy.App.ViewModels;

/// <summary>File operation actions (create, archive, rename, delete, copy/paste, permissions) for a browser.</summary>
internal sealed class FileBrowserOperationCoordinator
{
    private readonly FileBrowserViewModel _owner;

    public FileBrowserOperationCoordinator(FileBrowserViewModel owner) => _owner = owner;

    public async Task CreateDirectoryAsync(string name)
    {
        var trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length == 0) return;
        string? target = null;
        try
        {
            FileNameValidator.Validate(trimmed, Localization.TCurrent("i18n.file_ui.label_directory_name"));
            _owner.ClearErrorInternal();
            target = _owner.Backend.Combine(_owner.CurrentPath, trimmed);
            await _owner.Backend.CreateDirectoryAsync(target);
            _owner.StatusMessage = Localization.FormatCurrent("i18n.file_ui.directory_created_format", trimmed);
            await _owner.RefreshCoreAsyncInternal();
        }
        catch (Exception ex)
        {
            _owner.SetErrorInternal(Localization.FormatCurrent("i18n.file_ui.create_directory_failed_format", ex.Message), ex, target ?? _owner.CurrentPath);
        }
    }

    public async Task CreateFileAsync(string name)
    {
        var trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length == 0) return;
        string? target = null;
        try
        {
            FileNameValidator.Validate(trimmed, Localization.TCurrent("i18n.file_ui.label_file_name"));
            _owner.ClearErrorInternal();
            target = _owner.Backend.Combine(_owner.CurrentPath, trimmed);
            if (await _owner.Backend.ExistsAsync(target))
            {
                _owner.SetErrorInternal(Localization.FormatCurrent("i18n.file_ui.target_exists_format", trimmed));
                return;
            }
            await _owner.Backend.CreateFileAsync(target);
            _owner.StatusMessage = Localization.FormatCurrent("i18n.file_ui.file_created_format", trimmed);
            await _owner.RefreshCoreAsyncInternal();
            var created = _owner.FilteredEntries.FirstOrDefault(item => string.Equals(item.Name, trimmed, StringComparison.Ordinal));
            if (created is not null) _owner.SetSelectedEntries([created]);
        }
        catch (Exception ex)
        {
            _owner.SetErrorInternal(Localization.FormatCurrent("i18n.file_ui.create_file_failed_format", ex.Message), ex, target ?? _owner.CurrentPath);
        }
    }

    public async Task CreateArchiveAsync(string archiveName)
    {
        var items = _owner.EffectiveSelectionInternal();
        if (items.Count == 0)
        {
            _owner.SetErrorInternal(Localization.TCurrent("i18n.file_ui.archive_select_items_required"));
            return;
        }
        var name = (archiveName ?? string.Empty).Trim();
        if (!FileArchiveSupport.TryDetectFormat(name, out var format))
        {
            _owner.SetErrorInternal(Localization.TCurrent("i18n.file_ui.archive_name_invalid_extension"));
            return;
        }
        try
        {
            FileArchiveSupport.ValidateEntryName(name, Localization.TCurrent("i18n.file_ui.label_archive_name"));
            _owner.ClearErrorInternal();
            var target = _owner.Backend.Combine(_owner.CurrentPath, name);
            if (await _owner.Backend.ExistsAsync(target))
            {
                _owner.SetErrorInternal(Localization.FormatCurrent("i18n.file_ui.target_exists_format", name));
                return;
            }
            _owner.StatusMessage = Localization.TCurrent("i18n.file_ui.compressing");
            await _owner.Backend.CreateArchiveAsync(target, items.Select(item => item.Entry).ToList(), format);
            _owner.StatusMessage = Localization.FormatCurrent("i18n.file_ui.archive_created_format", name);
            await _owner.RefreshCoreAsyncInternal();
            var created = _owner.FilteredEntries.FirstOrDefault(item => string.Equals(item.Name, name, StringComparison.Ordinal));
            if (created is not null) _owner.SetSelectedEntries([created]);
        }
        catch (Exception ex)
        {
            _owner.StatusMessage = string.Empty;
            var failedPrefix = Localization.FormatCurrent("i18n.file_ui.archive_create_failed_format", string.Empty);
            var message = ex.Message.StartsWith("压缩失败", StringComparison.Ordinal) || ex.Message.StartsWith(failedPrefix, StringComparison.Ordinal)
                ? ex.Message
                : Localization.FormatCurrent("i18n.file_ui.archive_create_failed_format", ex.Message);
            _owner.SetErrorInternal(message, ex);
        }
    }

    public async Task ExtractSelectedArchiveAsync(string? folderName = null)
    {
        var items = _owner.EffectiveSelectionInternal();
        if (items.Count != 1 || items[0].IsDirectory)
        {
            _owner.SetErrorInternal(Localization.TCurrent("i18n.file_ui.extract_select_archive_required"));
            return;
        }
        var archive = items[0];
        if (!FileArchiveSupport.TryDetectFormat(archive.Name, out var format))
        {
            _owner.SetErrorInternal(Localization.TCurrent("i18n.file_ui.extract_format_unsupported"));
            return;
        }
        var destinationName = string.IsNullOrWhiteSpace(folderName)
            ? FileArchiveSupport.SuggestFolderName(archive.Name)
            : folderName.Trim();
        try
        {
            FileArchiveSupport.ValidateEntryName(destinationName, Localization.TCurrent("i18n.file_ui.label_extract_target_dir_name"));
            _owner.ClearErrorInternal();
            var destination = _owner.Backend.Combine(_owner.CurrentPath, destinationName);
            if (await _owner.Backend.ExistsAsync(destination))
            {
                _owner.SetErrorInternal(Localization.FormatCurrent("i18n.file_ui.destination_dir_exists_format", destinationName));
                return;
            }
            _owner.StatusMessage = Localization.TCurrent("i18n.file_ui.extracting");
            await _owner.Backend.ExtractArchiveAsync(archive.Entry.FullPath, destination, format);
            _owner.StatusMessage = Localization.FormatCurrent("i18n.file_ui.extracted_to_format", destinationName);
            await _owner.RefreshCoreAsyncInternal();
            var created = _owner.FilteredEntries.FirstOrDefault(item => string.Equals(item.Name, destinationName, StringComparison.Ordinal));
            if (created is not null) _owner.SetSelectedEntries([created]);
        }
        catch (Exception ex)
        {
            _owner.StatusMessage = string.Empty;
            var failedPrefix = Localization.FormatCurrent("i18n.file_ui.archive_extract_failed_format", string.Empty);
            var message = ex.Message.StartsWith("解压失败", StringComparison.Ordinal) || ex.Message.StartsWith(failedPrefix, StringComparison.Ordinal)
                ? ex.Message
                : Localization.FormatCurrent("i18n.file_ui.archive_extract_failed_format", ex.Message);
            _owner.SetErrorInternal(message, ex);
        }
    }

    public async Task<bool> RenameSelectedAsync(string newName, bool overwrite = false)
    {
        if (_owner.SelectedEntry is not { } item || string.IsNullOrWhiteSpace(newName)) return false;
        var trimmed = newName.Trim();
        _owner.HasRenameConflict = false;
        if (string.Equals(trimmed, item.Name, StringComparison.Ordinal))
        {
            _owner.ClearErrorInternal();
            _owner.StatusMessage = Localization.TCurrent("i18n.file_ui.rename_name_unchanged");
            return false;
        }
        try
        {
            FileNameValidator.Validate(trimmed, Localization.TCurrent("i18n.file_ui.label_name"));
            _owner.ClearErrorInternal();
            var target = _owner.Backend.Combine(_owner.Backend.Parent(item.Entry.FullPath), trimmed);
            if (!overwrite && await _owner.Backend.ExistsAsync(target))
            {
                _owner.HasRenameConflict = true;
                _owner.ErrorMessage = Localization.FormatCurrent("i18n.file_ui.rename_conflict_format", trimmed);
                _owner.StatusMessage = string.Empty;
                return false;
            }
            await _owner.Backend.RenameAsync(item.Entry.FullPath, trimmed, overwrite);
            _owner.HasRenameConflict = false;
            _owner.StatusMessage = Localization.FormatCurrent("i18n.file_ui.renamed_format", item.Name, trimmed);
            await _owner.RefreshCoreAsyncInternal();
            return true;
        }
        catch (Exception ex)
        {
            _owner.HasRenameConflict = false;
            _owner.SetErrorInternal(Localization.FormatCurrent("i18n.file_ui.rename_failed_format", ex.Message), ex, item.Entry.FullPath);
            return false;
        }
    }

    public void CancelRenameConflict()
    {
        _owner.HasRenameConflict = false;
        _owner.ClearErrorInternal();
        _owner.StatusMessage = Localization.TCurrent("i18n.file_ui.rename_cancelled");
    }

    public async Task<bool> RevealInFileManagerAsync(string? path = null)
    {
        if (_owner.Backend.IsRemote)
        {
            _owner.ClearErrorInternal();
            _owner.ErrorMessage = Localization.TCurrent("i18n.file_ui.reveal_local_only");
            _owner.StatusMessage = string.Empty;
            return false;
        }
        var target = path ?? _owner.SelectedEntry?.Entry.FullPath ?? _owner.CurrentPath;
        try
        {
            _owner.ClearErrorInternal();
            await FileManagerService.LaunchRevealAsync(target);
            _owner.StatusMessage = path is null && _owner.SelectedEntry is not null
                ? Localization.FormatCurrent("i18n.file_ui.revealed_in_file_manager_format", _owner.SelectedEntry.Name)
                : Localization.FormatCurrent("i18n.file_ui.opened_file_manager_format", target);
            return true;
        }
        catch (Exception ex)
        {
            _owner.SetErrorInternal(Localization.FormatCurrent("i18n.file_ui.open_file_manager_failed_format", ex.Message), ex, target);
            return false;
        }
    }

    public async Task ChangePermissionsAsync(string mode)
    {
        var items = _owner.EffectiveSelectionInternal();
        if (items.Count == 0) return;
        try
        {
            UnixPermissionParser.ParseMode(mode);
            _owner.ClearErrorInternal();
            foreach (var item in items)
                await _owner.Backend.SetPermissionsAsync(item.Entry.FullPath, mode);
            _owner.StatusMessage = Localization.FormatCurrent("i18n.file_ui.permissions_changed_format", items.Count, mode);
            await _owner.RefreshCoreAsyncInternal();
        }
        catch (Exception ex)
        {
            _owner.SetErrorInternal(Localization.FormatCurrent("i18n.file_ui.change_permissions_failed_format", ex.Message), ex, items.Count == 1 ? items[0].Entry.FullPath : null);
        }
    }

    public async Task ChangeOwnerAsync(string owner)
    {
        var items = _owner.EffectiveSelectionInternal();
        if (items.Count == 0) return;
        try
        {
            UnixPermissionParser.ParseOwner(owner);
            _owner.ClearErrorInternal();
            foreach (var item in items)
                await _owner.Backend.SetOwnerAsync(item.Entry.FullPath, owner);
            _owner.StatusMessage = Localization.FormatCurrent("i18n.file_ui.owner_changed_format", items.Count, owner);
            await _owner.RefreshCoreAsyncInternal();
        }
        catch (Exception ex)
        {
            _owner.SetErrorInternal(Localization.FormatCurrent("i18n.file_ui.change_owner_failed_format", ex.Message), ex, items.Count == 1 ? items[0].Entry.FullPath : null);
        }
    }

    public async Task DeleteSelectedAsync(bool force = false)
    {
        var items = _owner.EffectiveSelectionInternal();
        if (items.Count == 0) return;
        if (force)
        {
            await DeleteSelectedForceAsync(items);
            return;
        }
        FileEntryItem? current = null;
        try
        {
            _owner.ClearErrorInternal();
            foreach (var item in items)
            {
                current = item;
                await _owner.Backend.DeleteAsync(item.Entry);
            }
            _owner.StatusMessage = items.Count == 1
                ? Localization.FormatCurrent("i18n.file_ui.deleted_single_format", items[0].Name)
                : Localization.FormatCurrent("i18n.file_ui.deleted_count_format", items.Count);
            _owner.SetSelectedEntries([]);
            await _owner.RefreshCoreAsyncInternal();
        }
        catch (Exception ex)
        {
            _owner.SetErrorInternal(Localization.FormatCurrent("i18n.file_ui.delete_failed_format", ex.Message), ex, current?.Entry.FullPath);
        }
    }

    private async Task DeleteSelectedForceAsync(IReadOnlyList<FileEntryItem> items)
    {
        _owner.ClearErrorInternal();
        var result = await FileBrowserOperationService.ForceDeleteAsync(_owner.Backend, items);
        var parts = new List<string> { Localization.FormatCurrent("i18n.file_ui.deleted_count_format", result.Deleted) };
        if (result.AlreadyGone > 0) parts.Add(Localization.FormatCurrent("i18n.file_ui.force_delete_ignored_gone_format", result.AlreadyGone));
        if (result.Failures.Count > 0) parts.Add(Localization.FormatCurrent("i18n.file_ui.force_delete_failed_count_format", result.Failures.Count));
        var joinedParts = string.Join(Localization.TCurrent("i18n.file_ui.list_separator_comma"), parts);
        _owner.StatusMessage = Localization.FormatCurrent("i18n.file_ui.force_delete_complete_format", joinedParts);
        _owner.SetSelectedEntries([]);
        await _owner.RefreshCoreAsyncInternal();
        if (result.Failures.Count > 0)
        {
            var failedPaths = result.Failures.Select(failure => failure.Item.Entry.FullPath).ToHashSet(StringComparer.Ordinal);
            var remaining = _owner.FilteredEntries.Where(entry => failedPaths.Contains(entry.Entry.FullPath)).ToList();
            if (remaining.Count > 0) _owner.SetSelectedEntries(remaining);
            _owner.ErrorMessage = Localization.FormatCurrent("i18n.file_ui.force_delete_incomplete_format", result.Failures.Count);
            _owner.ErrorDetail = string.Join(Environment.NewLine, result.Failures.Select(failure =>
                Localization.FormatCurrent("i18n.file_ui.error_target_line_format", failure.Item.Entry.FullPath) + Environment.NewLine +
                Localization.FormatCurrent("i18n.file_ui.error_reason_line_format", failure.Reason)));
        }
    }

    public void CopySelected(bool cut)
    {
        var items = _owner.EffectiveSelectionInternal();
        if (items.Count == 0) return;
        FileClipboard.Current.Set(_owner.Backend, items.Select(item => item.Entry), cut);
        _owner.StatusMessage = cut
            ? Localization.FormatCurrent("i18n.file_ui.cut_count_format", items.Count)
            : Localization.FormatCurrent("i18n.file_ui.copied_count_format", items.Count);
    }

    public async Task PasteIntoDirectoryAsync(string targetDirectory)
    {
        var (sourceBackend, sourceEntries, cut) = FileClipboard.Current.Snapshot();
        if (sourceBackend is null || sourceEntries.Count == 0)
        {
            _owner.StatusMessage = Localization.TCurrent("i18n.file_ui.clipboard_empty");
            return;
        }
        var targetDir = _owner.Backend.Normalize(targetDirectory);
        var copied = 0;
        var skipped = 0;
        var moved = new List<FileEntry>();
        try
        {
            _owner.ClearErrorInternal();
            foreach (var entry in sourceEntries)
            {
                if (entry.Kind == FileEntryKind.Link)
                    throw new NotSupportedException(Localization.FormatCurrent("i18n.file_ui.symlink_copy_unsupported_format", entry.Name));
                var directTarget = _owner.Backend.Combine(targetDir, entry.Name);
                var exists = await _owner.Backend.ExistsAsync(directTarget);
                if (string.Equals(_owner.Backend.Normalize(entry.FullPath), directTarget, StringComparison.Ordinal))
                    continue;
                string destination;
                if (exists && _owner.PasteConflictPolicy == TransferConflictPolicy.Skip)
                {
                    skipped++;
                    continue;
                }
                if (exists && _owner.PasteConflictPolicy == TransferConflictPolicy.KeepBoth)
                    destination = await FileBrowserOperationService.UniqueTargetPathAsync(_owner.Backend, targetDir, entry.Name, entry.Kind == FileEntryKind.Directory);
                else
                    destination = directTarget;
                await FileBrowserOperationService.CopyEntryAsync(_owner.Backend, sourceBackend, entry, destination);
                copied++;
                if (cut) moved.Add(entry);
            }
            if (cut && moved.Count == sourceEntries.Count)
            {
                foreach (var entry in moved)
                {
                    if (ReferenceEquals(sourceBackend, _owner.Backend) &&
                        string.Equals(_owner.Backend.Normalize(_owner.Backend.Parent(entry.FullPath)), targetDir, StringComparison.Ordinal))
                        continue;
                    await sourceBackend.DeleteAsync(entry);
                }
                FileClipboard.Current.Clear();
            }
            var skipText = skipped > 0 ? Localization.FormatCurrent("i18n.file_ui.paste_skipped_suffix_format", skipped) : string.Empty;
            _owner.StatusMessage = cut
                ? Localization.FormatCurrent("i18n.file_ui.moved_count_format", copied, targetDir, skipText)
                : Localization.FormatCurrent("i18n.file_ui.pasted_count_format", copied, targetDir, skipText);
            if (string.Equals(_owner.CurrentPath, targetDir, StringComparison.Ordinal)) await _owner.RefreshCoreAsyncInternal();
        }
        catch (Exception ex)
        {
            _owner.SetErrorInternal(Localization.FormatCurrent("i18n.file_ui.paste_failed_format", ex.Message), ex, targetDir);
            if (string.Equals(_owner.CurrentPath, targetDir, StringComparison.Ordinal)) await _owner.RefreshCoreAsyncInternal();
        }
    }

}
