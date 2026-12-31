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
            FileNameValidator.Validate(trimmed, "目录名");
            _owner.ClearErrorInternal();
            target = _owner.Backend.Combine(_owner.CurrentPath, trimmed);
            await _owner.Backend.CreateDirectoryAsync(target);
            _owner.StatusMessage = $"已新建目录：{trimmed}";
            await _owner.RefreshCoreAsyncInternal();
        }
        catch (Exception ex)
        {
            _owner.SetErrorInternal("新建目录失败：" + ex.Message, ex, target ?? _owner.CurrentPath);
        }
    }

    public async Task CreateFileAsync(string name)
    {
        var trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length == 0) return;
        string? target = null;
        try
        {
            FileNameValidator.Validate(trimmed, "文件名");
            _owner.ClearErrorInternal();
            target = _owner.Backend.Combine(_owner.CurrentPath, trimmed);
            if (await _owner.Backend.ExistsAsync(target))
            {
                _owner.SetErrorInternal("目标已存在：" + trimmed);
                return;
            }
            await _owner.Backend.CreateFileAsync(target);
            _owner.StatusMessage = $"已新建文件：{trimmed}";
            await _owner.RefreshCoreAsyncInternal();
            var created = _owner.FilteredEntries.FirstOrDefault(item => string.Equals(item.Name, trimmed, StringComparison.Ordinal));
            if (created is not null) _owner.SetSelectedEntries([created]);
        }
        catch (Exception ex)
        {
            _owner.SetErrorInternal("新建文件失败：" + ex.Message, ex, target ?? _owner.CurrentPath);
        }
    }

    public async Task CreateArchiveAsync(string archiveName)
    {
        var items = _owner.EffectiveSelectionInternal();
        if (items.Count == 0)
        {
            _owner.SetErrorInternal("请先选择要压缩的文件或目录。");
            return;
        }
        var name = (archiveName ?? string.Empty).Trim();
        if (!FileArchiveSupport.TryDetectFormat(name, out var format))
        {
            _owner.SetErrorInternal("压缩包名称需以 .tar.gz/.tgz 或 .zip 结尾。");
            return;
        }
        try
        {
            FileArchiveSupport.ValidateEntryName(name, "压缩包名称");
            _owner.ClearErrorInternal();
            var target = _owner.Backend.Combine(_owner.CurrentPath, name);
            if (await _owner.Backend.ExistsAsync(target))
            {
                _owner.SetErrorInternal("目标已存在：" + name);
                return;
            }
            _owner.StatusMessage = "正在压缩…";
            await _owner.Backend.CreateArchiveAsync(target, items.Select(item => item.Entry).ToList(), format);
            _owner.StatusMessage = $"已创建压缩包：{name}";
            await _owner.RefreshCoreAsyncInternal();
            var created = _owner.FilteredEntries.FirstOrDefault(item => string.Equals(item.Name, name, StringComparison.Ordinal));
            if (created is not null) _owner.SetSelectedEntries([created]);
        }
        catch (Exception ex)
        {
            _owner.StatusMessage = string.Empty;
            _owner.SetErrorInternal(ex.Message.StartsWith("压缩失败", StringComparison.Ordinal) ? ex.Message : "压缩失败：" + ex.Message, ex);
        }
    }

    public async Task ExtractSelectedArchiveAsync(string? folderName = null)
    {
        var items = _owner.EffectiveSelectionInternal();
        if (items.Count != 1 || items[0].IsDirectory)
        {
            _owner.SetErrorInternal("请选择一个压缩包文件再解压。");
            return;
        }
        var archive = items[0];
        if (!FileArchiveSupport.TryDetectFormat(archive.Name, out var format))
        {
            _owner.SetErrorInternal("仅支持解压 .tar.gz/.tgz/.zip 压缩包。");
            return;
        }
        var destinationName = string.IsNullOrWhiteSpace(folderName)
            ? FileArchiveSupport.SuggestFolderName(archive.Name)
            : folderName.Trim();
        try
        {
            FileArchiveSupport.ValidateEntryName(destinationName, "解压目标目录名称");
            _owner.ClearErrorInternal();
            var destination = _owner.Backend.Combine(_owner.CurrentPath, destinationName);
            if (await _owner.Backend.ExistsAsync(destination))
            {
                _owner.SetErrorInternal("目标目录已存在：" + destinationName);
                return;
            }
            _owner.StatusMessage = "正在解压…";
            await _owner.Backend.ExtractArchiveAsync(archive.Entry.FullPath, destination, format);
            _owner.StatusMessage = $"已解压到：{destinationName}";
            await _owner.RefreshCoreAsyncInternal();
            var created = _owner.FilteredEntries.FirstOrDefault(item => string.Equals(item.Name, destinationName, StringComparison.Ordinal));
            if (created is not null) _owner.SetSelectedEntries([created]);
        }
        catch (Exception ex)
        {
            _owner.StatusMessage = string.Empty;
            _owner.SetErrorInternal(ex.Message.StartsWith("解压失败", StringComparison.Ordinal) ? ex.Message : "解压失败：" + ex.Message, ex);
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
            _owner.StatusMessage = "名称未变，未执行重命名。";
            return false;
        }
        try
        {
            FileNameValidator.Validate(trimmed, "名称");
            _owner.ClearErrorInternal();
            var target = _owner.Backend.Combine(_owner.Backend.Parent(item.Entry.FullPath), trimmed);
            if (!overwrite && await _owner.Backend.ExistsAsync(target))
            {
                _owner.HasRenameConflict = true;
                _owner.ErrorMessage = $"重命名冲突：目标「{trimmed}」已存在。";
                _owner.StatusMessage = string.Empty;
                return false;
            }
            await _owner.Backend.RenameAsync(item.Entry.FullPath, trimmed, overwrite);
            _owner.HasRenameConflict = false;
            _owner.StatusMessage = $"已重命名：{item.Name} → {trimmed}";
            await _owner.RefreshCoreAsyncInternal();
            return true;
        }
        catch (Exception ex)
        {
            _owner.HasRenameConflict = false;
            _owner.SetErrorInternal("重命名失败：" + ex.Message, ex, item.Entry.FullPath);
            return false;
        }
    }

    public void CancelRenameConflict()
    {
        _owner.HasRenameConflict = false;
        _owner.ClearErrorInternal();
        _owner.StatusMessage = "已取消重命名。";
    }

    public async Task<bool> RevealInFileManagerAsync(string? path = null)
    {
        if (_owner.Backend.IsRemote)
        {
            _owner.ClearErrorInternal();
            _owner.ErrorMessage = "仅本地文件支持在系统文件管理器中显示。";
            _owner.StatusMessage = string.Empty;
            return false;
        }
        var target = path ?? _owner.SelectedEntry?.Entry.FullPath ?? _owner.CurrentPath;
        try
        {
            _owner.ClearErrorInternal();
            await FileManagerService.LaunchRevealAsync(target);
            _owner.StatusMessage = path is null && _owner.SelectedEntry is not null
                ? $"已在系统文件管理器中显示：{_owner.SelectedEntry.Name}"
                : $"已打开系统文件管理器：{target}";
            return true;
        }
        catch (Exception ex)
        {
            _owner.SetErrorInternal("打开系统文件管理器失败：" + ex.Message, ex, target);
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
            _owner.StatusMessage = $"已修改 {items.Count} 项权限为 {mode}";
            await _owner.RefreshCoreAsyncInternal();
        }
        catch (Exception ex)
        {
            _owner.SetErrorInternal("修改权限失败：" + ex.Message, ex, items.Count == 1 ? items[0].Entry.FullPath : null);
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
            _owner.StatusMessage = $"已修改 {items.Count} 项属主为 {owner}";
            await _owner.RefreshCoreAsyncInternal();
        }
        catch (Exception ex)
        {
            _owner.SetErrorInternal("修改属主失败：" + ex.Message, ex, items.Count == 1 ? items[0].Entry.FullPath : null);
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
            _owner.StatusMessage = items.Count == 1 ? $"已删除：{items[0].Name}" : $"已删除 {items.Count} 项";
            _owner.SetSelectedEntries([]);
            await _owner.RefreshCoreAsyncInternal();
        }
        catch (Exception ex)
        {
            _owner.SetErrorInternal("删除失败：" + ex.Message, ex, current?.Entry.FullPath);
        }
    }

    private async Task DeleteSelectedForceAsync(IReadOnlyList<FileEntryItem> items)
    {
        _owner.ClearErrorInternal();
        var result = await FileBrowserOperationService.ForceDeleteAsync(_owner.Backend, items);
        var parts = new List<string> { $"已删除 {result.Deleted} 项" };
        if (result.AlreadyGone > 0) parts.Add($"忽略 {result.AlreadyGone} 项已不存在");
        if (result.Failures.Count > 0) parts.Add($"{result.Failures.Count} 项失败");
        _owner.StatusMessage = "强制删除完成：" + string.Join("，", parts) + "。";
        _owner.SetSelectedEntries([]);
        await _owner.RefreshCoreAsyncInternal();
        if (result.Failures.Count > 0)
        {
            var failedPaths = result.Failures.Select(failure => failure.Item.Entry.FullPath).ToHashSet(StringComparer.Ordinal);
            var remaining = _owner.FilteredEntries.Where(entry => failedPaths.Contains(entry.Entry.FullPath)).ToList();
            if (remaining.Count > 0) _owner.SetSelectedEntries(remaining);
            _owner.ErrorMessage = $"强制删除：{result.Failures.Count} 项未能删除（其余已继续处理）。";
            _owner.ErrorDetail = string.Join(Environment.NewLine, result.Failures.Select(failure =>
                $"目标：{failure.Item.Entry.FullPath}{Environment.NewLine}原因：{failure.Reason}"));
        }
    }

    public void CopySelected(bool cut)
    {
        var items = _owner.EffectiveSelectionInternal();
        if (items.Count == 0) return;
        FileClipboard.Current.Set(_owner.Backend, items.Select(item => item.Entry), cut);
        _owner.StatusMessage = cut ? $"已剪切 {items.Count} 项" : $"已复制 {items.Count} 项";
    }

    public async Task PasteIntoDirectoryAsync(string targetDirectory)
    {
        var (sourceBackend, sourceEntries, cut) = FileClipboard.Current.Snapshot();
        if (sourceBackend is null || sourceEntries.Count == 0)
        {
            _owner.StatusMessage = "剪贴板没有可粘贴的文件。";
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
                    throw new NotSupportedException($"出于安全考虑不支持复制或移动符号链接：{entry.Name}");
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
            var skipText = skipped > 0 ? $"，跳过 {skipped} 项" : string.Empty;
            _owner.StatusMessage = cut ? $"已移动 {copied} 项到 {targetDir}{skipText}" : $"已粘贴 {copied} 项到 {targetDir}{skipText}";
            if (string.Equals(_owner.CurrentPath, targetDir, StringComparison.Ordinal)) await _owner.RefreshCoreAsyncInternal();
        }
        catch (Exception ex)
        {
            _owner.SetErrorInternal("粘贴失败：" + ex.Message, ex, targetDir);
            if (string.Equals(_owner.CurrentPath, targetDir, StringComparison.Ordinal)) await _owner.RefreshCoreAsyncInternal();
        }
    }

}
