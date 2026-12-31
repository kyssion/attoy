using Attoy.App.ViewModels;
using Attoy.Remote;

namespace Attoy.App.Services;

public sealed record ForceDeleteResult(int Deleted, int AlreadyGone, IReadOnlyList<(FileEntryItem Item, string Reason)> Failures);

/// <summary>Reusable file-browser copy/delete helpers across local, SFTP and SCP backends.</summary>
public static class FileBrowserOperationService
{
    public static async Task<string> UniqueTargetPathAsync(IFileBackend backend, string directory, string name, bool directoryEntry)
    {
        var candidate = backend.Combine(directory, name);
        if (!await backend.ExistsAsync(candidate)) return candidate;
        var stem = Path.GetFileNameWithoutExtension(name);
        var extension = directoryEntry ? string.Empty : Path.GetExtension(name);
        if (string.IsNullOrEmpty(stem)) stem = name;
        for (var i = 1; i < 1000; i++)
        {
            var next = backend.Combine(directory, $"{stem} ({i}){extension}");
            if (!await backend.ExistsAsync(next)) return next;
        }
        return backend.Combine(directory, $"{stem} ({Guid.NewGuid():N}){extension}");
    }

    public static async Task CopyEntryAsync(IFileBackend targetBackend, IFileBackend source, FileEntry entry, string destination)
    {
        if (entry.Kind == FileEntryKind.Link)
            throw new NotSupportedException(Localization.FormatCurrent("i18n.service.file_browser.symlink_copy_unsupported", entry.Name));
        if (entry.Kind == FileEntryKind.Directory)
        {
            await targetBackend.CreateDirectoryAsync(destination);
            await CopyDirectoryContentsAsync(targetBackend, source, entry.FullPath, destination);
        }
        else
        {
            await CopyFileAsync(targetBackend, source, entry.FullPath, destination);
        }
    }

    private static async Task CopyDirectoryContentsAsync(IFileBackend targetBackend, IFileBackend source, string sourceDir, string targetDir)
    {
        IReadOnlyList<FileEntry> children;
        try { children = await source.ListAsync(sourceDir); }
        catch (Exception) { return; }
        foreach (var child in children)
        {
            var destination = await UniqueTargetPathAsync(targetBackend, targetDir, child.Name, child.Kind == FileEntryKind.Directory);
            if (child.Kind == FileEntryKind.Directory)
            {
                await targetBackend.CreateDirectoryAsync(destination);
                await CopyDirectoryContentsAsync(targetBackend, source, child.FullPath, destination);
            }
            else
            {
                await CopyFileAsync(targetBackend, source, child.FullPath, destination);
            }
        }
    }

    private static async Task CopyFileAsync(IFileBackend targetBackend, IFileBackend source, string sourcePath, string destination)
    {
        if (source.IsRemote && targetBackend.IsRemote)
        {
            var temp = Path.Combine(Path.GetTempPath(), "attoy-copy-" + Guid.NewGuid().ToString("N"));
            try
            {
                await source.DownloadAsync(sourcePath, temp, null);
                await targetBackend.UploadAsync(temp, destination, null);
            }
            finally { try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { } }
        }
        else if (source.IsRemote)
        {
            await source.DownloadAsync(sourcePath, destination, null);
        }
        else
        {
            await targetBackend.UploadAsync(sourcePath, destination, null);
        }
    }

    public static async Task<ForceDeleteResult> ForceDeleteAsync(IFileBackend backend, IReadOnlyList<FileEntryItem> items)
    {
        var deleted = 0;
        var alreadyGone = 0;
        var failures = new List<(FileEntryItem Item, string Reason)>();
        foreach (var item in items)
        {
            try
            {
                await backend.DeleteAsync(item.Entry);
                deleted++;
            }
            catch (Exception ex)
            {
                if (ex is FileNotFoundException or DirectoryNotFoundException)
                {
                    alreadyGone++;
                    continue;
                }
                bool exists;
                try { exists = await backend.ExistsAsync(item.Entry.FullPath); }
                catch (Exception) { exists = true; }
                if (!exists)
                {
                    alreadyGone++;
                    continue;
                }
                failures.Add((item, ex.Message));
            }
        }
        return new ForceDeleteResult(deleted, alreadyGone, failures);
    }
}
