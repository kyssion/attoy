using System.Formats.Tar;
using System.IO.Compression;
using Attoy.Remote;

namespace Attoy.App.Services;

/// <summary>Archive formats supported by the file panel (server-side and local).</summary>
public enum ArchiveFormat
{
    TarGz,
    Zip,
}

public static class FileArchiveSupport
{
    public static bool TryDetectFormat(string fileName, out ArchiveFormat format)
    {
        var lower = (fileName ?? string.Empty).Trim().ToLowerInvariant();
        if (lower.EndsWith(".tar.gz", StringComparison.Ordinal) || lower.EndsWith(".tgz", StringComparison.Ordinal))
        {
            format = ArchiveFormat.TarGz;
            return true;
        }
        if (lower.EndsWith(".zip", StringComparison.Ordinal))
        {
            format = ArchiveFormat.Zip;
            return true;
        }
        format = default;
        return false;
    }

    public static string SuggestFolderName(string archiveName)
    {
        var name = archiveName ?? string.Empty;
        var lower = name.ToLowerInvariant();
        foreach (var suffix in new[] { ".tar.gz", ".tgz", ".zip" })
        {
            if (!lower.EndsWith(suffix, StringComparison.Ordinal)) continue;
            var stem = name[..^suffix.Length];
            if (!string.IsNullOrWhiteSpace(stem)) return stem;
            break;
        }
        return "archive";
    }

    public static string ValidateEntryName(string? name, string label)
    {
        var value = name ?? string.Empty;
        if (string.IsNullOrWhiteSpace(value) || value is "." or ".." ||
            value.IndexOfAny(['/', '\\', '\0']) >= 0 || value.Any(char.IsControl))
            throw new ArgumentException(Localization.FormatCurrent("i18n.service.common.invalid_label", label));
        return value;
    }

    public static (string Directory, string ArchiveName, IReadOnlyList<string> EntryNames) ValidateCreate(
        IFileBackend backend, string archivePath, IReadOnlyList<FileEntry> entries)
    {
        if (entries.Count == 0) throw new ArgumentException(Localization.TCurrent("i18n.service.archive.no_entries"));
        var archive = backend.Normalize(archivePath);
        var archiveName = backend.IsRemote ? RemotePath.FileName(archive) : Path.GetFileName(archive);
        ValidateEntryName(archiveName, Localization.TCurrent("i18n.service.archive.label_archive_name"));
        var directory = backend.Parent(archive);
        var names = new List<string>(entries.Count);
        foreach (var entry in entries)
        {
            if (entry.Kind == FileEntryKind.Link)
                throw new NotSupportedException(Localization.FormatCurrent("i18n.service.archive.link_unsupported", entry.Name));
            var parent = backend.Parent(backend.Normalize(entry.FullPath));
            if (!string.Equals(parent, directory, StringComparison.Ordinal))
                throw new ArgumentException(Localization.TCurrent("i18n.service.archive.only_current_directory"));
            ValidateEntryName(entry.Name, Localization.TCurrent("i18n.service.archive.label_entry_name"));
            names.Add(entry.Name);
        }
        return (directory, archiveName, names);
    }

    public static string DescribeResultFailure(RemoteCommandResult result, string action)
    {
        var output = result.CombinedOutput;
        if (result.Truncated)
            return Localization.FormatCurrent("i18n.service.archive.result_failure_truncated", action);
        return string.IsNullOrWhiteSpace(output)
            ? Localization.FormatCurrent("i18n.service.archive.result_failure_exit", action, result.ExitCode)
            : Localization.FormatCurrent("i18n.service.archive.failed", action, output);
    }

    internal static string ResolveExtractedPath(string root, string entryName)
    {
        var name = (entryName ?? string.Empty).Replace('\\', '/');
        if (name.Length == 0 || name.StartsWith('/') || name.Any(ch => ch == '\0') ||
            name.Split('/').Any(part => part == ".."))
            throw new InvalidDataException(Localization.FormatCurrent("i18n.service.archive.unsafe_path", entryName));
        var rootFull = Path.GetFullPath(root);
        var full = Path.GetFullPath(Path.Combine(rootFull, name));
        if (!string.Equals(full, rootFull, StringComparison.Ordinal) &&
            !full.StartsWith(rootFull + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new InvalidDataException(Localization.FormatCurrent("i18n.service.archive.unsafe_path", entryName));
        return full;
    }
}

/// <summary>Builds POSIX shell commands for server-side tar.gz/zip creation and extraction.</summary>
public static class FileArchiveCommandBuilder
{
    private static string Quote(string value) => RemoteArchiveCommands.Quote(value);

    private static string ShellPath(string path)
    {
        var value = (path ?? string.Empty).Trim();
        if (value.Length == 0 || value == ".") return ".";
        if (value.StartsWith('/')) return value;
        if (value.StartsWith("./", StringComparison.Ordinal) || value.StartsWith("../", StringComparison.Ordinal)) return value;
        return "./" + value;
    }

    public static string BuildCreate(string directory, string archiveName, IReadOnlyList<string> entryNames, ArchiveFormat format)
    {
        if (entryNames.Count == 0) throw new ArgumentException(Localization.TCurrent("i18n.service.archive.no_entries"));
        var check = format == ArchiveFormat.TarGz
            ? "command -v tar >/dev/null 2>&1 && command -v gzip >/dev/null 2>&1"
            : "command -v zip >/dev/null 2>&1";
        var missing = format == ArchiveFormat.TarGz ? Localization.TCurrent("i18n.service.archive.missing_tool_tar") : Localization.TCurrent("i18n.service.archive.missing_tool_zip");
        var archive = ShellPath(archiveName);
        var entries = string.Join(" ", entryNames.Select(Quote));
        var target = format == ArchiveFormat.TarGz
            ? $"tar -czf {Quote(archive)} -- {entries}"
            : $"zip -r -q {Quote(archive)} -- {entries}";
        return $"if ! {check}; then echo {Quote(missing)} >&2; exit 127; fi; " +
               $"cd -- {Quote(ShellPath(directory))} || exit 1; " +
               $"if [ -e {Quote(archive)} ] || [ -L {Quote(archive)} ]; then echo {Quote(Localization.FormatCurrent("i18n.service.file.target_exists", archiveName))} >&2; exit 1; fi; " +
               $"{target}; rc=$?; if [ $rc -ne 0 ]; then rm -f -- {Quote(archive)}; fi; exit $rc";
    }

    public static string BuildExtract(string archivePath, string destinationDirectory, ArchiveFormat format)
    {
        var check = format == ArchiveFormat.TarGz
            ? "command -v tar >/dev/null 2>&1 && command -v gzip >/dev/null 2>&1"
            : "command -v unzip >/dev/null 2>&1";
        var missing = format == ArchiveFormat.TarGz ? Localization.TCurrent("i18n.service.archive.missing_tool_tar") : Localization.TCurrent("i18n.service.archive.missing_tool_unzip");
        var archive = ShellPath(archivePath);
        var destination = ShellPath(destinationDirectory);
        var unpack = format == ArchiveFormat.TarGz
            ? $"tar -xf {Quote(archive)} -C {Quote(destination)}"
            : $"unzip -q -n {Quote(archive)} -d {Quote(destination)}";
        return $"if ! {check}; then echo {Quote(missing)} >&2; exit 127; fi; " +
               $"if [ -e {Quote(destination)} ] || [ -L {Quote(destination)} ]; then echo {Quote(Localization.FormatCurrent("i18n.service.file.target_dir_exists", destinationDirectory))} >&2; exit 1; fi; " +
               $"mkdir -- {Quote(destination)} || exit 1; " +
               $"{unpack}; rc=$?; if [ $rc -ne 0 ]; then rm -rf -- {Quote(destination)}; fi; exit $rc";
    }
}

/// <summary>Runs archive commands over an SSH exec channel (SFTP and SCP backends).</summary>
public static class FileArchiveRemoteOperations
{
    public const int MaxOutputBytes = 8192;

    public static async Task CreateAsync(
        IRemoteCommandExecutor executor,
        IFileBackend backend,
        string archivePath,
        IReadOnlyList<FileEntry> entries,
        ArchiveFormat format,
        CancellationToken cancellationToken = default)
    {
        var normalizedArchive = backend.Normalize(archivePath);
        if (await backend.ExistsAsync(normalizedArchive, cancellationToken))
            throw new IOException(Localization.FormatCurrent("i18n.service.file.target_exists", backend.IsRemote ? RemotePath.FileName(normalizedArchive) : Path.GetFileName(normalizedArchive)));
        var (directory, archiveName, names) = FileArchiveSupport.ValidateCreate(backend, normalizedArchive, entries);
        var command = FileArchiveCommandBuilder.BuildCreate(directory, archiveName, names, format);
        await RunAsync(executor, command, Localization.TCurrent("i18n.service.archive.action_compress"), cancellationToken);
    }

    public static async Task ExtractAsync(
        IRemoteCommandExecutor executor,
        IFileBackend backend,
        string archivePath,
        string destinationDirectory,
        ArchiveFormat format,
        CancellationToken cancellationToken = default)
    {
        var archive = backend.Normalize(archivePath);
        var destination = backend.Normalize(destinationDirectory);
        if (await backend.ExistsAsync(destination, cancellationToken))
            throw new IOException(Localization.FormatCurrent("i18n.service.file.target_dir_exists", backend.IsRemote ? RemotePath.FileName(destination) : Path.GetFileName(destination)));
        var command = FileArchiveCommandBuilder.BuildExtract(archive, destination, format);
        await RunAsync(executor, command, Localization.TCurrent("i18n.service.archive.action_extract"), cancellationToken);
    }

    private static async Task RunAsync(IRemoteCommandExecutor executor, string command, string action, CancellationToken cancellationToken)
    {
        RemoteCommandResult result;
        try
        {
            result = await executor.RunAsync(command, MaxOutputBytes, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new IOException(Localization.FormatCurrent("i18n.service.archive.failed", action, ex.Message), ex);
        }
        if (!result.Success)
            throw new IOException(FileArchiveSupport.DescribeResultFailure(result, action));
    }
}

/// <summary>Local tar.gz/zip creation and extraction with path traversal protection.</summary>
public static class LocalFileArchiveOperations
{
    public static async Task CreateAsync(LocalFileBackend backend, string archivePath, IReadOnlyList<FileEntry> entries, ArchiveFormat format, CancellationToken cancellationToken)
    {
        var archive = backend.Normalize(archivePath);
        if (await backend.ExistsAsync(archive, cancellationToken))
            throw new IOException(Localization.FormatCurrent("i18n.service.file.target_exists", Path.GetFileName(archive)));
        var (directory, _, _) = FileArchiveSupport.ValidateCreate(backend, archive, entries);
        var temp = Path.Combine(directory, "." + Path.GetFileName(archive) + ".attoy-part-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            if (format == ArchiveFormat.TarGz)
                await CreateTarGzAsync(backend, temp, entries, cancellationToken);
            else
                await CreateZipAsync(backend, temp, entries, cancellationToken);
            if (await backend.ExistsAsync(archive, cancellationToken))
                throw new IOException(Localization.FormatCurrent("i18n.service.file.target_exists", Path.GetFileName(archive)));
            File.Move(temp, archive, overwrite: false);
        }
        catch
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { }
            throw;
        }
    }

    private static async Task CreateTarGzAsync(LocalFileBackend backend, string archivePath, IReadOnlyList<FileEntry> entries, CancellationToken cancellationToken)
    {
        await using var file = new FileStream(archivePath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true);
        await using var gzip = new GZipStream(file, CompressionLevel.Fastest, leaveOpen: false);
        using var tar = new TarWriter(gzip, TarEntryFormat.Pax, leaveOpen: false);
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry.Kind == FileEntryKind.Directory)
            {
                await tar.WriteEntryAsync(new PaxTarEntry(TarEntryType.Directory, entry.Name + "/"), cancellationToken);
                var scan = await ScanDirectoryAsync(backend, entry, cancellationToken);
                foreach (var dir in scan.Directories)
                    await tar.WriteEntryAsync(new PaxTarEntry(TarEntryType.Directory, entry.Name + "/" + dir + "/"), cancellationToken);
                foreach (var item in scan.Files)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await tar.WriteEntryAsync(item.FullPath, entry.Name + "/" + item.RelativePath, cancellationToken);
                }
            }
            else
            {
                await tar.WriteEntryAsync(entry.FullPath, entry.Name, cancellationToken);
            }
        }
    }

    private static async Task CreateZipAsync(LocalFileBackend backend, string archivePath, IReadOnlyList<FileEntry> entries, CancellationToken cancellationToken)
    {
        await using var file = new FileStream(archivePath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true);
        using var zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: false);
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry.Kind == FileEntryKind.Directory)
            {
                zip.CreateEntry(entry.Name + "/");
                var scan = await ScanDirectoryAsync(backend, entry, cancellationToken);
                foreach (var dir in scan.Directories) zip.CreateEntry(entry.Name + "/" + dir + "/");
                foreach (var item in scan.Files)
                {
                    var zipEntry = zip.CreateEntry(entry.Name + "/" + item.RelativePath, CompressionLevel.Fastest);
                    await using var target = zipEntry.Open();
                    await using var source = new FileStream(item.FullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true);
                    await source.CopyToAsync(target, 65536, cancellationToken);
                }
            }
            else
            {
                var zipEntry = zip.CreateEntry(entry.Name, CompressionLevel.Fastest);
                await using var target = zipEntry.Open();
                await using var source = new FileStream(entry.FullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true);
                await source.CopyToAsync(target, 65536, cancellationToken);
            }
        }
    }

    private static async Task<FolderTransferScanResult> ScanDirectoryAsync(LocalFileBackend backend, FileEntry entry, CancellationToken cancellationToken)
    {
        var scan = await FolderTransferScanner.ScanAsync(backend, entry, cancellationToken: cancellationToken);
        if (scan.LimitReached) throw new IOException(scan.LimitReason);
        if (scan.Errors.Count > 0) throw new IOException(Localization.FormatCurrent("i18n.service.archive.scan_failed", scan.Errors[0]));
        return scan;
    }

    public static async Task ExtractAsync(LocalFileBackend backend, string archivePath, string destinationDirectory, ArchiveFormat format, CancellationToken cancellationToken)
    {
        var archive = backend.Normalize(archivePath);
        var destination = backend.Normalize(destinationDirectory);
        if (!File.Exists(archive)) throw new FileNotFoundException(Localization.FormatCurrent("i18n.service.archive.missing", Path.GetFileName(archive)), archive);
        if (await backend.ExistsAsync(destination, cancellationToken))
            throw new IOException(Localization.FormatCurrent("i18n.service.file.target_dir_exists", Path.GetFileName(destination)));
        var parent = Path.GetDirectoryName(destination);
        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
        var temp = Path.Combine(parent ?? ".", "." + Path.GetFileName(destination) + ".attoy-extract-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(temp);
        try
        {
            if (format == ArchiveFormat.TarGz)
                await ExtractTarGzAsync(archive, temp, cancellationToken);
            else
                ExtractZip(archive, temp);
            if (await backend.ExistsAsync(destination, cancellationToken))
                throw new IOException(Localization.FormatCurrent("i18n.service.file.target_dir_exists", Path.GetFileName(destination)));
            Directory.Move(temp, destination);
        }
        catch
        {
            try { if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true); } catch (IOException) { }
            throw;
        }
    }

    private static async Task ExtractTarGzAsync(string archivePath, string destinationRoot, CancellationToken cancellationToken)
    {
        await using var file = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true);
        await using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var reader = new TarReader(gzip);
        while (await reader.GetNextEntryAsync(copyData: false, cancellationToken) is { } entry)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry.EntryType is TarEntryType.GlobalExtendedAttributes or TarEntryType.ExtendedAttributes) continue;
            var target = FileArchiveSupport.ResolveExtractedPath(destinationRoot, entry.Name);
            if (entry.EntryType == TarEntryType.Directory)
            {
                Directory.CreateDirectory(target);
                continue;
            }
            if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile or TarEntryType.ContiguousFile))
                throw new InvalidDataException(Localization.FormatCurrent("i18n.service.archive.unsupported_entry_type", entry.EntryType));
            var parent = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
            await entry.ExtractToFileAsync(target, overwrite: true, cancellationToken);
        }
    }

    private static void ExtractZip(string archivePath, string destinationRoot)
    {
        using var archive = ZipFile.OpenRead(archivePath);
        foreach (var entry in archive.Entries)
        {
            var target = FileArchiveSupport.ResolveExtractedPath(destinationRoot, entry.FullName);
            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
            {
                Directory.CreateDirectory(target);
                continue;
            }
            var parent = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
            entry.ExtractToFile(target, overwrite: true);
        }
    }
}
