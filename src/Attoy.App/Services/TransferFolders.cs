using System.Formats.Tar;
using System.IO.Compression;
using Attoy.Remote;

namespace Attoy.App.Services;

/// <summary>One file discovered inside a recursively scanned transfer folder.</summary>
public sealed record FolderTransferFile(string RelativePath, string FullPath, long Size);

/// <summary>Bounded recursive scan result used for folder upload/download queue items.</summary>
public sealed record FolderTransferScanResult(
    string RootName,
    string RootPath,
    IReadOnlyList<FolderTransferFile> Files,
    IReadOnlyList<string> Directories,
    long TotalBytes,
    int SkippedLinks,
    bool LimitReached,
    string LimitReason,
    IReadOnlyList<string> Errors)
{
    public int FileCount => Files.Count;
    public int DirectoryCount => Directories.Count;
}

/// <summary>
/// Scans a folder through a local/SFTP backend without following symbolic links.
/// Limits match the transfer plan: 100,000 files and 128 nested directory levels.
/// </summary>
public static class FolderTransferScanner
{
    public const int MaxItems = 100_000;
    public const int MaxDepth = 128;

    public static async Task<FolderTransferScanResult> ScanAsync(
        IFileBackend backend,
        FileEntry root,
        int maxItems = MaxItems,
        int maxDepth = MaxDepth,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(backend);
        ArgumentNullException.ThrowIfNull(root);
        maxItems = Math.Max(1, maxItems);
        maxDepth = Math.Max(0, maxDepth);
        var files = new List<FolderTransferFile>();
        var directories = new List<string>();
        var errors = new List<string>();
        var skippedLinks = 0;
        var totalBytes = 0L;
        var limitReached = false;
        var limitReason = string.Empty;
        var rootName = string.IsNullOrWhiteSpace(root.Name)
            ? (backend.IsRemote ? RemotePath.FileName(root.FullPath) : Path.GetFileName(root.FullPath))
            : root.Name;
        if (string.IsNullOrWhiteSpace(rootName)) rootName = "folder";
        var queue = new Queue<(string FullPath, string Relative, int Depth)>();
        queue.Enqueue((root.FullPath, string.Empty, 0));
        while (queue.Count > 0 && !limitReached)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (directory, relative, depth) = queue.Dequeue();
            IReadOnlyList<FileEntry> entries;
            try { entries = await backend.ListAsync(directory, cancellationToken); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (errors.Count < 20) errors.Add($"{directory}: {ex.Message}");
                continue;
            }
            foreach (var entry in entries.OrderBy(e => e.Name, StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (entry.Name is "." or "..") continue;
                var childRelative = relative.Length == 0 ? entry.Name : relative + "/" + entry.Name;
                if (entry.Kind == FileEntryKind.Link)
                {
                    skippedLinks++;
                    continue;
                }
                if (entry.Kind == FileEntryKind.Directory)
                {
                    var childDepth = depth + 1;
                    if (childDepth > maxDepth)
                    {
                        limitReached = true;
                        limitReason = Localization.FormatCurrent("i18n.service.transfer_folders.depth_limit", maxDepth, childRelative);
                        break;
                    }
                    directories.Add(childRelative);
                    queue.Enqueue((entry.FullPath, childRelative, childDepth));
                    continue;
                }
                if (entry.Kind != FileEntryKind.File) continue;
                if (files.Count >= maxItems)
                {
                    limitReached = true;
                    limitReason = Localization.FormatCurrent("i18n.service.transfer_folders.items_limit", maxItems);
                    break;
                }
                var size = Math.Max(0, entry.Size);
                files.Add(new FolderTransferFile(childRelative, entry.FullPath, size));
                totalBytes += size;
            }
        }
        return new FolderTransferScanResult(
            rootName, root.FullPath, files, directories, totalBytes, skippedLinks,
            limitReached, limitReason, errors);
    }
}

/// <summary>Builds a tar.gz from an already scanned folder without following symlinks.</summary>
public static class FolderArchiveBuilder
{
    public static async Task<long> CreateTarGzAsync(
        FolderTransferScanResult scan,
        string rootEntryName,
        string archivePath,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scan);
        var root = (string.IsNullOrWhiteSpace(rootEntryName) ? scan.RootName : rootEntryName)
            .Replace('\\', '/').Trim('/');
        if (root.Length == 0 || root is "." or "..")
            throw new InvalidOperationException(Localization.TCurrent("i18n.service.transfer_folders.invalid_root"));
        var directory = Path.GetDirectoryName(archivePath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        await using (var file = new FileStream(archivePath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true))
        await using (var gzip = new GZipStream(file, CompressionLevel.Fastest, leaveOpen: false))
        using (var tar = new TarWriter(gzip, TarEntryFormat.Pax, leaveOpen: false))
        {
            await tar.WriteEntryAsync(new PaxTarEntry(TarEntryType.Directory, root + "/"), cancellationToken);
            foreach (var dir in scan.Directories)
                await tar.WriteEntryAsync(new PaxTarEntry(TarEntryType.Directory, root + "/" + dir + "/"), cancellationToken);
            foreach (var item in scan.Files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await tar.WriteEntryAsync(item.FullPath, root + "/" + item.RelativePath, cancellationToken);
            }
        }
        return new FileInfo(archivePath).Length;
    }
}

/// <summary>Builds single-quoted POSIX shell commands for remote tar.gz extraction.</summary>
public static class RemoteArchiveCommands
{
    public const string ProbeTarGzip = "command -v tar >/dev/null 2>&1 && command -v gzip >/dev/null 2>&1";

    public static string Quote(string value) => "'" + (value ?? string.Empty).Replace("'", "'\\''") + "'";

    public static string BuildExtract(string archivePath, string targetDirectory)
    {
        var archive = Quote(archivePath);
        var target = Quote(targetDirectory);
        return $"tar -xzf {archive} -C {target}; __attoy_rc=$?; rm -f -- {archive}; exit $__attoy_rc";
    }

    public static string BuildRemove(string archivePath) => $"rm -f -- {Quote(archivePath)}";
}

/// <summary>Runs remote tar/gzip probes, extraction and cleanup through an SSH command executor.</summary>
public sealed class RemoteArchiveExtractor
{
    public const int MaxOutputBytes = 4096;

    public static async Task<bool> IsAvailableAsync(IRemoteCommandExecutor executor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(executor);
        try
        {
            var result = await executor.RunAsync(RemoteArchiveCommands.ProbeTarGzip, 512, cancellationToken).ConfigureAwait(false);
            return result.Success;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public static Task<RemoteCommandResult> ExtractAsync(
        IRemoteCommandExecutor executor,
        string archivePath,
        string targetDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(executor);
        return executor.RunAsync(RemoteArchiveCommands.BuildExtract(archivePath, targetDirectory), MaxOutputBytes, cancellationToken);
    }

    public static async Task RemoveAsync(IRemoteCommandExecutor executor, string archivePath, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(executor);
        try { await executor.RunAsync(RemoteArchiveCommands.BuildRemove(archivePath), 512, cancellationToken).ConfigureAwait(false); }
        catch (Exception) { }
    }
}
