using System.Security.Cryptography;
using Attoy.Protocols.Ssh;
using Attoy.Remote;

namespace Attoy.App.Services;

public enum FileEntryKind
{
    File,
    Directory,
    Link,
    Other,
}

public sealed record FileEntry(
    string Name,
    string FullPath,
    long Size,
    FileEntryKind Kind,
    string Permissions,
    DateTimeOffset? Modified);

public interface IFileBackend
{
    bool IsRemote { get; }
    string Normalize(string path);
    string Combine(string directory, string name);
    string Parent(string path);
    Task<IReadOnlyList<FileEntry>> ListAsync(string path, CancellationToken cancellationToken = default);
    Task<bool> ExistsAsync(string path, CancellationToken cancellationToken = default);
    Task CreateDirectoryAsync(string path, CancellationToken cancellationToken = default);
    Task RenameAsync(string path, string newName, bool overwrite = false, CancellationToken cancellationToken = default);
    Task DeleteAsync(FileEntry entry, CancellationToken cancellationToken = default);
    /// <summary>Copies a local source file to the target represented by this backend (local copy or SFTP upload).</summary>
    Task UploadAsync(string localPath, string remotePath, Action<long>? progress, CancellationToken cancellationToken = default);
    Task UploadAtomicAsync(string localPath, string remotePath, Action<long>? progress, CancellationToken cancellationToken = default) =>
        UploadAsync(localPath, remotePath, progress, cancellationToken);
    /// <summary>Copies a source represented by this backend (remote download or local copy) to a local path.</summary>
    Task DownloadAsync(string remotePath, string localPath, Action<long>? progress, CancellationToken cancellationToken = default);
    /// <summary>Upload with a stable partial path and prefix-validated resume from an existing partial file.</summary>
    Task UploadResumableAsync(string localPath, string remotePath, string partialPath, Action<long>? progress, CancellationToken cancellationToken = default) =>
        UploadAsync(localPath, remotePath, progress, cancellationToken);
    /// <summary>Download with a stable partial path and prefix-validated resume from an existing partial file.</summary>
    Task DownloadResumableAsync(string remotePath, string localPath, string partialPath, Action<long>? progress, CancellationToken cancellationToken = default) =>
        DownloadAsync(remotePath, localPath, progress, cancellationToken);
    /// <summary>Changes Unix permissions using an octal string (e.g. 0644) or rwx string (e.g. rwxr-xr-x).</summary>
    Task SetPermissionsAsync(string path, string permissions, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("permission editing is not supported by this backend");
    /// <summary>Changes owner using "uid:gid" (either part may be empty to keep it).</summary>
    Task SetOwnerAsync(string path, string owner, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("owner editing is not supported by this backend");
    /// <summary>Reads last-write time for preserving timestamps during transfers; null when unsupported or missing.</summary>
    Task<DateTimeOffset?> GetLastWriteTimeAsync(string path, CancellationToken cancellationToken = default) =>
        Task.FromResult<DateTimeOffset?>(null);
    /// <summary>Sets last-write time after a transfer.</summary>
    Task SetLastWriteTimeAsync(string path, DateTimeOffset modifiedUtc, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("preserving modification time is not supported by this backend");
    /// <summary>Creates a new empty file; fails when the path already exists.</summary>
    Task CreateFileAsync(string path, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("file creation is not supported by this backend");
    /// <summary>Creates a tar.gz/zip archive in the same directory as the selected entries.</summary>
    Task CreateArchiveAsync(string archivePath, IReadOnlyList<FileEntry> entries, ArchiveFormat format, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("archive creation is not supported by this backend");
    /// <summary>Extracts a tar.gz/zip archive into a new destination directory.</summary>
    Task ExtractArchiveAsync(string archivePath, string destinationDirectory, ArchiveFormat format, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("archive extraction is not supported by this backend");
}

/// <summary>Parses Unix permission strings for local and SFTP backends.</summary>
public static class UnixPermissionParser
{
    public static UnixFileMode ParseMode(string text)
    {
        var value = (text ?? string.Empty).Trim();
        if (value.Length is 3 or 4 && value.All(ch => ch is >= '0' and <= '7'))
        {
            var mode = Convert.ToInt32(value, 8);
            return (UnixFileMode)mode;
        }
        if (value.Length == 9)
        {
            UnixFileMode mode = 0;
            var bits = new[]
            {
                UnixFileMode.UserRead, UnixFileMode.UserWrite, UnixFileMode.UserExecute,
                UnixFileMode.GroupRead, UnixFileMode.GroupWrite, UnixFileMode.GroupExecute,
                UnixFileMode.OtherRead, UnixFileMode.OtherWrite, UnixFileMode.OtherExecute,
            };
            for (var i = 0; i < 9; i++)
            {
                var ch = value[i];
                var allowed = (i % 3) switch { 0 => 'r', 1 => 'w', _ => 'x' };
                if (ch == allowed) mode |= bits[i];
                else if (ch != '-') throw new ArgumentException(Localization.TCurrent("i18n.service.file.permission_format"));
            }
            return mode;
        }
        throw new ArgumentException(Localization.TCurrent("i18n.service.file.permission_format"));
    }

    public static (int? Uid, int? Gid) ParseOwner(string text)
    {
        var parts = (text ?? string.Empty).Trim().Split(':', 2);
        if (parts.Length == 0 || (parts.Length == 1 && parts[0].Length == 0))
            throw new ArgumentException(Localization.TCurrent("i18n.service.file.owner_format"));
        int? uid = null, gid = null;
        if (parts[0].Length > 0)
        {
            if (!int.TryParse(parts[0], out var parsed) || parsed < 0) throw new ArgumentException(Localization.TCurrent("i18n.service.file.uid_invalid"));
            uid = parsed;
        }
        if (parts.Length > 1 && parts[1].Length > 0)
        {
            if (!int.TryParse(parts[1], out var parsed) || parsed < 0) throw new ArgumentException(Localization.TCurrent("i18n.service.file.gid_invalid"));
            gid = parsed;
        }
        return (uid, gid);
    }
}

/// <summary>POSIX-style path helpers for remote SFTP paths (root is "." unless absolute).</summary>
public static class RemotePath
{
    public static string Normalize(string? path)
    {
        var raw = (path ?? string.Empty).Trim().Replace('\\', '/');
        if (raw.Length == 0 || raw == "~") return ".";
        var absolute = raw.StartsWith('/');
        var parts = new List<string>();
        foreach (var piece in raw.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (piece == ".") continue;
            if (piece == "..")
            {
                if (parts.Count > 0) parts.RemoveAt(parts.Count - 1);
                continue;
            }
            parts.Add(piece);
        }
        if (absolute) return "/" + string.Join('/', parts);
        return parts.Count == 0 ? "." : string.Join('/', parts);
    }

    public static string Combine(string directory, string name)
    {
        var dir = Normalize(directory);
        var nameNormalized = name.Replace('\\', '/').Trim('/');
        if (nameNormalized.Length == 0) return dir;
        if (dir == ".") return Normalize(nameNormalized);
        if (dir == "/") return Normalize("/" + nameNormalized);
        return Normalize(dir + "/" + nameNormalized);
    }

    public static string Parent(string path)
    {
        var normalized = Normalize(path);
        if (normalized is "." or "/") return normalized;
        var absolute = normalized.StartsWith('/');
        var trimmed = normalized.Trim('/');
        var slash = trimmed.LastIndexOf('/');
        if (slash < 0) return absolute ? "/" : ".";
        var parent = trimmed[..slash];
        if (absolute) return "/" + parent;
        return parent.Length == 0 ? "." : parent;
    }

    public static string FileName(string path)
    {
        var normalized = Normalize(path);
        if (normalized is "." or "/") return string.Empty;
        var slash = normalized.LastIndexOf('/');
        return slash < 0 ? normalized : normalized[(slash + 1)..];
    }
}

public sealed class LocalFileBackend : IFileBackend
{
    public bool IsRemote => false;

    public string Normalize(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        try { return Path.GetFullPath(path.Trim()); }
        catch (Exception) { return path.Trim(); }
    }

    public string Combine(string directory, string name)
    {
        if (Path.IsPathRooted(name)) return Path.GetFullPath(name);
        return Path.GetFullPath(Path.Combine(Normalize(directory), name));
    }

    public string Parent(string path)
    {
        var normalized = Normalize(path);
        var parent = Directory.GetParent(normalized);
        return parent?.FullName ?? normalized;
    }

    public Task<IReadOnlyList<FileEntry>> ListAsync(string path, CancellationToken cancellationToken = default) =>
        Task.Run<IReadOnlyList<FileEntry>>(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directory = Normalize(path);
            var result = new List<FileEntry>();
            foreach (var entryPath in Directory.EnumerateFileSystemEntries(directory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var attributes = File.GetAttributes(entryPath);
                    var isDirectory = (attributes & FileAttributes.Directory) != 0;
                    var isLink = (attributes & FileAttributes.ReparsePoint) != 0;
                    var kind = isLink ? FileEntryKind.Link : isDirectory ? FileEntryKind.Directory : FileEntryKind.File;
                    long size = 0;
                    if (!isDirectory)
                    {
                        try { size = new FileInfo(entryPath).Length; } catch (IOException) { }
                    }
                    DateTimeOffset? modified = null;
                    try { modified = File.GetLastWriteTimeUtc(entryPath); } catch (IOException) { }
                    result.Add(new FileEntry(Path.GetFileName(entryPath), entryPath, size, kind, FormatPermissions(entryPath, isDirectory), modified));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            return result;
        }, cancellationToken);

    public Task<bool> ExistsAsync(string path, CancellationToken cancellationToken = default) =>
        Task.FromResult(File.Exists(path) || Directory.Exists(path) || IsSymlink(path));

    public Task<DateTimeOffset?> GetLastWriteTimeAsync(string path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var normalized = Normalize(path);
        try
        {
            if (File.Exists(normalized) || IsSymlink(normalized))
                return Task.FromResult<DateTimeOffset?>(new DateTimeOffset(File.GetLastWriteTimeUtc(normalized), TimeSpan.Zero));
            if (Directory.Exists(normalized))
                return Task.FromResult<DateTimeOffset?>(new DateTimeOffset(Directory.GetLastWriteTimeUtc(normalized), TimeSpan.Zero));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return Task.FromResult<DateTimeOffset?>(null);
    }

    public Task SetLastWriteTimeAsync(string path, DateTimeOffset modifiedUtc, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var normalized = Normalize(path);
        var utc = modifiedUtc.UtcDateTime;
        if (File.Exists(normalized) || IsSymlink(normalized))
            File.SetLastWriteTimeUtc(normalized, utc);
        else if (Directory.Exists(normalized))
            Directory.SetLastWriteTimeUtc(normalized, utc);
        else
            throw new FileNotFoundException(Localization.FormatCurrent("i18n.service.file.mtime_path_missing", normalized), normalized);
        return Task.CompletedTask;
    }

    private static bool IsSymlink(string path)
    {
        try { return new FileInfo(path).LinkTarget is not null || new DirectoryInfo(path).LinkTarget is not null; }
        catch (Exception) { return false; }
    }

    public Task CreateDirectoryAsync(string path, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(path);
        return Task.CompletedTask;
    }

    public Task RenameAsync(string path, string newName, bool overwrite = false, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(newName) || newName.IndexOfAny(['/', '\\']) >= 0 || newName is "." or "..")
            throw new ArgumentException(Localization.TCurrent("i18n.service.file.invalid_name"));
        var source = Normalize(path);
        var trimmed = newName.Trim();
        var target = Combine(Parent(source), trimmed);
        if (string.Equals(source, target, StringComparison.Ordinal)) return Task.CompletedTask;
        if (File.Exists(target) || Directory.Exists(target) || IsSymlink(target))
        {
            if (!overwrite) throw new IOException(Localization.FormatCurrent("i18n.service.file.target_exists", trimmed));
            if (Directory.Exists(target))
                throw new IOException(Localization.FormatCurrent("i18n.service.file.target_dir_exists_no_overwrite", trimmed));
            if (!IsSymlink(source) && Directory.Exists(source))
                throw new IOException(Localization.FormatCurrent("i18n.service.file.dir_rename_no_overwrite", trimmed));
            File.Move(source, target, overwrite: true);
            return Task.CompletedTask;
        }
        if (!IsSymlink(source) && Directory.Exists(source)) Directory.Move(source, target);
        else File.Move(source, target);
        return Task.CompletedTask;
    }

    public Task DeleteAsync(FileEntry entry, CancellationToken cancellationToken = default)
    {
        // Never recurse through a symbolic link: remove only the link itself.
        if (IsSymlink(entry.FullPath))
        {
            File.Delete(entry.FullPath);
            return Task.CompletedTask;
        }
        if (entry.Kind == FileEntryKind.Directory)
        {
            if (Directory.Exists(entry.FullPath)) Directory.Delete(entry.FullPath, recursive: true);
        }
        else if (File.Exists(entry.FullPath))
        {
            File.Delete(entry.FullPath);
        }
        return Task.CompletedTask;
    }

    public Task CreateFileAsync(string path, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested) throw new OperationCanceledException(cancellationToken);
        var normalized = Normalize(path);
        if (File.Exists(normalized) || Directory.Exists(normalized) || IsSymlink(normalized))
            throw new IOException(Localization.FormatCurrent("i18n.service.file.target_exists", Path.GetFileName(normalized)));
        var directory = Path.GetDirectoryName(normalized);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        using var stream = new FileStream(normalized, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        return Task.CompletedTask;
    }

    public Task CreateArchiveAsync(string archivePath, IReadOnlyList<FileEntry> entries, ArchiveFormat format, CancellationToken cancellationToken = default) =>
        LocalFileArchiveOperations.CreateAsync(this, archivePath, entries, format, cancellationToken);

    public Task ExtractArchiveAsync(string archivePath, string destinationDirectory, ArchiveFormat format, CancellationToken cancellationToken = default) =>
        LocalFileArchiveOperations.ExtractAsync(this, archivePath, destinationDirectory, format, cancellationToken);

    public Task SetPermissionsAsync(string path, string permissions, CancellationToken cancellationToken = default)
    {
        if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException(Localization.TCurrent("i18n.service.file.os_permission_unsupported"));
        File.SetUnixFileMode(path, UnixPermissionParser.ParseMode(permissions));
        return Task.CompletedTask;
    }

    [System.Runtime.InteropServices.DllImport("libc", SetLastError = true, EntryPoint = "chown")]
    private static extern int Chown(string path, int owner, int group);

    public Task SetOwnerAsync(string path, string owner, CancellationToken cancellationToken = default)
    {
        if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException(Localization.TCurrent("i18n.service.file.os_owner_unsupported"));
        var (uid, gid) = UnixPermissionParser.ParseOwner(owner);
        if (Chown(path, uid ?? -1, gid ?? -1) != 0)
            throw new IOException(Localization.FormatCurrent("i18n.service.file.chown_failed", System.Runtime.InteropServices.Marshal.GetLastWin32Error()));
        return Task.CompletedTask;
    }

    public Task UploadAsync(string localPath, string remotePath, Action<long>? progress, CancellationToken cancellationToken = default) =>
        CopyLocalResumeAsync(localPath, remotePath, remotePath + ".attoy-part-" + Guid.NewGuid().ToString("N")[..8], progress, cancellationToken);

    public Task DownloadAsync(string remotePath, string localPath, Action<long>? progress, CancellationToken cancellationToken = default) =>
        CopyLocalResumeAsync(remotePath, localPath, localPath + ".attoy-part-" + Guid.NewGuid().ToString("N")[..8], progress, cancellationToken);

    public Task UploadResumableAsync(string localPath, string remotePath, string partialPath, Action<long>? progress, CancellationToken cancellationToken = default) =>
        CopyLocalResumeAsync(localPath, remotePath, partialPath, progress, cancellationToken);

    public Task DownloadResumableAsync(string remotePath, string localPath, string partialPath, Action<long>? progress, CancellationToken cancellationToken = default) =>
        CopyLocalResumeAsync(remotePath, localPath, partialPath, progress, cancellationToken);

    private static async Task CopyLocalResumeAsync(string sourcePath, string targetPath, string partialPath, Action<long>? progress, CancellationToken cancellationToken)
    {
        var targetDirectory = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrEmpty(targetDirectory)) Directory.CreateDirectory(targetDirectory);
        var partialDirectory = Path.GetDirectoryName(partialPath);
        if (!string.IsNullOrEmpty(partialDirectory)) Directory.CreateDirectory(partialDirectory);
        var sourceLength = new FileInfo(sourcePath).Length;
        long offset = File.Exists(partialPath) ? new FileInfo(partialPath).Length : 0;
        if (offset > sourceLength)
        {
            File.Delete(partialPath);
            offset = 0;
        }
        if (offset > 0 && !await PrefixMatchesAsync(sourcePath, partialPath, offset, cancellationToken))
        {
            File.Delete(partialPath);
            offset = 0;
        }
        await using (var source = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true))
        await using (var target = new FileStream(partialPath, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, 65536, useAsync: true))
        {
            target.SetLength(offset);
            if (offset > 0)
            {
                source.Seek(offset, SeekOrigin.Begin);
                target.Seek(offset, SeekOrigin.Begin);
            }
            long position = offset;
            var buffer = new byte[65536];
            int read;
            while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                position += read;
                progress?.Invoke(position);
            }
            await target.FlushAsync(cancellationToken);
        }
        File.Move(partialPath, targetPath, overwrite: true);
    }

    internal static async Task<bool> PrefixMatchesAsync(string sourcePath, string partialPath, long count, CancellationToken cancellationToken)
    {
        if (count <= 0) return true;
        await using var a = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true);
        await using var b = new FileStream(partialPath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true);
        if (a.Length < count || b.Length < count) return false;
        using var hashA = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var hashB = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var bufferA = new byte[65536];
        var bufferB = new byte[65536];
        long remaining = count;
        while (remaining > 0)
        {
            var toRead = (int)Math.Min(bufferA.Length, remaining);
            var readA = await a.ReadAsync(bufferA.AsMemory(0, toRead), cancellationToken);
            var readB = await b.ReadAsync(bufferB.AsMemory(0, toRead), cancellationToken);
            if (readA <= 0 || readA != readB) return false;
            hashA.AppendData(bufferA, 0, readA);
            hashB.AppendData(bufferB, 0, readB);
            remaining -= readA;
        }
        return CryptographicOperations.FixedTimeEquals(hashA.GetHashAndReset(), hashB.GetHashAndReset());
    }

    internal static async Task<string?> HashLocalPrefixAsync(string path, long count, CancellationToken cancellationToken)
    {
        if (!File.Exists(path)) return null;
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true);
        if (stream.Length < count) return null;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[65536];
        long remaining = count;
        while (remaining > 0)
        {
            var toRead = (int)Math.Min(buffer.Length, remaining);
            var read = await stream.ReadAsync(buffer.AsMemory(0, toRead), cancellationToken);
            if (read <= 0) return null;
            hash.AppendData(buffer, 0, read);
            remaining -= read;
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static string FormatPermissions(string path, bool isDirectory)
    {
        if (OperatingSystem.IsWindows()) return isDirectory ? "dir" : "file";
        try
        {
            var mode = File.GetUnixFileMode(path);
            const string rwx = "rwx";
            var chars = new char[9];
            var bits = new[]
            {
                UnixFileMode.UserRead, UnixFileMode.UserWrite, UnixFileMode.UserExecute,
                UnixFileMode.GroupRead, UnixFileMode.GroupWrite, UnixFileMode.GroupExecute,
                UnixFileMode.OtherRead, UnixFileMode.OtherWrite, UnixFileMode.OtherExecute,
            };
            for (var i = 0; i < 9; i++) chars[i] = mode.HasFlag(bits[i]) ? rwx[i % 3] : '-';
            return new string(chars);
        }
        catch (Exception) { return string.Empty; }
    }
}

public sealed class SftpFileBackend : IFileBackend
{
    private readonly SshSftpClient _client;
    private readonly IRemoteCommandExecutor? _executor;

    public SftpFileBackend(SshSftpClient client, IRemoteCommandExecutor? executor = null)
    {
        _client = client;
        _executor = executor;
    }

    public bool IsRemote => true;
    public string Normalize(string path) => RemotePath.Normalize(path);
    public string Combine(string directory, string name) => RemotePath.Combine(directory, name);
    public string Parent(string path) => RemotePath.Parent(path);

    public async Task<IReadOnlyList<FileEntry>> ListAsync(string path, CancellationToken cancellationToken = default)
    {
        var normalized = Normalize(path);
        var raw = await _client.ListAsync(normalized, cancellationToken);
        var result = new List<FileEntry>(raw.Count);
        foreach (var entry in raw)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var normalizedEntryPath = entry.Path.Replace('\\', '/');
            var name = normalizedEntryPath.TrimEnd('/');
            var slash = name.LastIndexOf('/');
            if (slash >= 0) name = name[(slash + 1)..];
            if (name.Length == 0 || name is "." or "..") continue;
            var kind = entry.Type.Contains("Directory", StringComparison.OrdinalIgnoreCase)
                ? FileEntryKind.Directory
                : entry.Type.Contains("Link", StringComparison.OrdinalIgnoreCase)
                    ? FileEntryKind.Link
                    : entry.Type.Contains("File", StringComparison.OrdinalIgnoreCase)
                        ? FileEntryKind.File
                        : FileEntryKind.Other;
            // Keep FullPath relative when the requested directory is relative,
            // matching CurrentPath regardless of whether the server reports
            // absolute paths in directory listings.
            var fullPath = normalized.StartsWith('/')
                ? (normalizedEntryPath.StartsWith('/') ? Normalize(normalizedEntryPath) : Combine(normalized, name))
                : Combine(normalized, name);
            result.Add(new FileEntry(name, fullPath, entry.Length, kind, entry.Permissions, null));
        }
        return result;
    }

    public async Task<bool> ExistsAsync(string path, CancellationToken cancellationToken = default)
    {
        var normalized = Normalize(path);
        if (normalized is "." or "/") return true;
        try
        {
            var parent = Parent(normalized);
            var name = RemotePath.FileName(normalized);
            var entries = await ListAsync(parent, cancellationToken);
            return entries.Any(entry => string.Equals(entry.Name, name, StringComparison.Ordinal));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
    }

    public async Task CreateDirectoryAsync(string path, CancellationToken cancellationToken = default) =>
        await _client.CreateDirectoryAsync(Normalize(path), createParents: true, cancellationToken);

    public async Task RenameAsync(string path, string newName, bool overwrite = false, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(newName) || newName.IndexOfAny(['/', '\\']) >= 0 || newName is "." or "..")
            throw new ArgumentException(Localization.TCurrent("i18n.service.file.invalid_name"));
        var source = Normalize(path);
        var trimmed = newName.Trim();
        var parent = Parent(source);
        var target = Combine(parent, trimmed);
        if (string.Equals(source, target, StringComparison.Ordinal)) return;
        var entries = await ListAsync(parent, cancellationToken);
        var sourceEntry = entries.FirstOrDefault(entry => string.Equals(entry.Name, RemotePath.FileName(source), StringComparison.Ordinal));
        var targetEntry = entries.FirstOrDefault(entry => string.Equals(entry.Name, RemotePath.FileName(target), StringComparison.Ordinal));
        if (targetEntry is not null)
        {
            if (!overwrite) throw new IOException(Localization.FormatCurrent("i18n.service.file.target_exists", trimmed));
            if (targetEntry.Kind == FileEntryKind.Directory)
                throw new IOException(Localization.FormatCurrent("i18n.service.file.target_dir_exists_no_overwrite", trimmed));
            if (sourceEntry?.Kind == FileEntryKind.Directory)
                throw new IOException(Localization.FormatCurrent("i18n.service.file.dir_rename_no_overwrite", trimmed));
            await RenameWithRollbackAsync(source, target, cancellationToken);
            return;
        }
        await _client.RenameAsync(source, target, cancellationToken);
    }

    private async Task RenameWithRollbackAsync(string source, string target, CancellationToken cancellationToken)
    {
        var backup = target + ".attoy-bak-" + Guid.NewGuid().ToString("N")[..8];
        await _client.RenameAsync(target, backup, cancellationToken);
        try
        {
            await _client.RenameAsync(source, target, cancellationToken);
        }
        catch
        {
            try { await _client.RenameAsync(backup, target, cancellationToken); } catch (Exception) { }
            throw;
        }
        try { await _client.DeleteFileAsync(backup, cancellationToken); } catch (Exception) { }
    }

    public async Task DeleteAsync(FileEntry entry, CancellationToken cancellationToken = default)
    {
        if (entry.Kind == FileEntryKind.Link)
        {
            await _client.DeleteFileAsync(entry.FullPath, cancellationToken);
            return;
        }
        if (entry.Kind == FileEntryKind.Directory)
            await _client.DeleteDirectoryAsync(entry.FullPath, recursive: true, cancellationToken);
        else
            await _client.DeleteFileAsync(entry.FullPath, cancellationToken);
    }

    public async Task SetPermissionsAsync(string path, string permissions, CancellationToken cancellationToken = default)
    {
        var mode = (uint)UnixPermissionParser.ParseMode(permissions);
        await _client.SetPermissionsAsync(Normalize(path), (Tmds.Ssh.UnixFilePermissions)mode, cancellationToken);
    }

    public async Task SetOwnerAsync(string path, string owner, CancellationToken cancellationToken = default)
    {
        var (uid, gid) = UnixPermissionParser.ParseOwner(owner);
        await _client.SetOwnerAsync(Normalize(path), uid ?? -1, gid ?? -1, cancellationToken);
    }

    public async Task<DateTimeOffset?> GetLastWriteTimeAsync(string path, CancellationToken cancellationToken = default)
    {
        try
        {
            return await _client.GetLastWriteTimeAsync(Normalize(path), cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    public async Task SetLastWriteTimeAsync(string path, DateTimeOffset modifiedUtc, CancellationToken cancellationToken = default) =>
        await _client.SetLastWriteTimeAsync(Normalize(path), modifiedUtc, cancellationToken);

    public async Task CreateFileAsync(string path, CancellationToken cancellationToken = default)
    {
        var normalized = Normalize(path);
        if (await ExistsAsync(normalized, cancellationToken))
            throw new IOException(Localization.FormatCurrent("i18n.service.file.target_exists", RemotePath.FileName(normalized)));
        try
        {
            await _client.WriteAllBytesAsync(normalized, ReadOnlyMemory<byte>.Empty, overwrite: false, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new IOException(Localization.FormatCurrent("i18n.service.file.create_failed", ex.Message), ex);
        }
    }

    private IRemoteCommandExecutor RequireExecutor() =>
        _executor ?? throw new NotSupportedException(Localization.TCurrent("i18n.service.file.sftp_executor_missing"));

    public Task CreateArchiveAsync(string archivePath, IReadOnlyList<FileEntry> entries, ArchiveFormat format, CancellationToken cancellationToken = default) =>
        FileArchiveRemoteOperations.CreateAsync(RequireExecutor(), this, archivePath, entries, format, cancellationToken);

    public Task ExtractArchiveAsync(string archivePath, string destinationDirectory, ArchiveFormat format, CancellationToken cancellationToken = default) =>
        FileArchiveRemoteOperations.ExtractAsync(RequireExecutor(), this, archivePath, destinationDirectory, format, cancellationToken);

    public Task UploadAsync(string localPath, string remotePath, Action<long>? progress, CancellationToken cancellationToken = default)
    {
        var target = Normalize(remotePath);
        return UploadResumableAsync(localPath, target, target + ".attoy-part-" + Guid.NewGuid().ToString("N")[..8], progress, cancellationToken);
    }

    public async Task UploadResumableAsync(string localPath, string remotePath, string partialPath, Action<long>? progress, CancellationToken cancellationToken = default)
    {
        var target = Normalize(remotePath);
        var partial = Normalize(partialPath);
        var localLength = new FileInfo(localPath).Length;
        long offset = 0;
        try { offset = await _client.GetFileLengthAsync(partial, cancellationToken); }
        catch (Exception ex) when (ex is not OperationCanceledException) { offset = 0; }
        if (offset > localLength)
        {
            try { await _client.DeleteFileAsync(partial, cancellationToken); } catch (Exception) { }
            offset = 0;
        }
        if (offset > 0)
        {
            var localHash = await LocalFileBackend.HashLocalPrefixAsync(localPath, offset, cancellationToken);
            var remoteHash = await _client.HashPrefixAsync(partial, offset, cancellationToken);
            if (localHash is null || remoteHash is null || !string.Equals(localHash, remoteHash, StringComparison.Ordinal))
            {
                try { await _client.DeleteFileAsync(partial, cancellationToken); } catch (Exception) { }
                offset = 0;
            }
        }
        await _client.UploadResumeAsync(localPath, partial, offset, progress, cancellationToken);
        try
        {
            await _client.RenameAsync(partial, target, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (!await ExistsAsync(target, cancellationToken)) throw;
            await RenameWithRollbackAsync(partial, target, cancellationToken);
        }
    }

    public Task DownloadAsync(string remotePath, string localPath, Action<long>? progress, CancellationToken cancellationToken = default) =>
        DownloadResumableAsync(remotePath, localPath, localPath + ".attoy-part-" + Guid.NewGuid().ToString("N")[..8], progress, cancellationToken);

    public async Task DownloadResumableAsync(string remotePath, string localPath, string partialPath, Action<long>? progress, CancellationToken cancellationToken = default)
    {
        var directory = Path.GetDirectoryName(localPath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        var partialDirectory = Path.GetDirectoryName(partialPath);
        if (!string.IsNullOrEmpty(partialDirectory)) Directory.CreateDirectory(partialDirectory);
        var source = Normalize(remotePath);
        long remoteLength = 0;
        try { remoteLength = await _client.GetFileLengthAsync(source, cancellationToken); } catch (Exception ex) when (ex is not OperationCanceledException) { remoteLength = 0; }
        long offset = File.Exists(partialPath) ? new FileInfo(partialPath).Length : 0;
        if (offset > remoteLength)
        {
            File.Delete(partialPath);
            offset = 0;
        }
        if (offset > 0)
        {
            var localHash = await LocalFileBackend.HashLocalPrefixAsync(partialPath, offset, cancellationToken);
            var remoteHash = await _client.HashPrefixAsync(source, offset, cancellationToken);
            if (localHash is null || remoteHash is null || !string.Equals(localHash, remoteHash, StringComparison.Ordinal))
            {
                File.Delete(partialPath);
                offset = 0;
            }
        }
        await _client.DownloadResumeAsync(source, partialPath, offset, progress, cancellationToken);
        File.Move(partialPath, localPath, overwrite: true);
    }
}

/// <summary>
/// SCP file backend used when SFTP is unavailable or the host selects SCP.
/// Listing/attributes are approximated from `ls -lAn`; resume is explicitly unsupported.
/// </summary>
public sealed class ScpFileBackend : IFileBackend
{
    private readonly ISshSession _session;
    private readonly ScpClient _scp;

    public ScpFileBackend(ISshSession session)
    {
        _session = session;
        _scp = new ScpClient(session);
    }

    public bool IsRemote => true;
    public string Normalize(string path) => RemotePath.Normalize(path);
    public string Combine(string directory, string name) => RemotePath.Combine(directory, name);
    public string Parent(string path) => RemotePath.Parent(path);

    private async Task<(int ExitCode, string Stdout, string Stderr)> RunAsync(string command, CancellationToken cancellationToken)
    {
        using var process = await _session.OpenExecAsync(command, cancellationToken);
        try { process.WriteEof(); } catch (Exception) { }
        var reader = new StreamReader(process.StandardOutput, System.Text.Encoding.UTF8);
        var stdout = await reader.ReadToEndAsync(cancellationToken);
        var exit = await process.WaitForExitAsync(cancellationToken);
        return (exit, stdout, process.StandardError);
    }

    public async Task<IReadOnlyList<FileEntry>> ListAsync(string path, CancellationToken cancellationToken = default)
    {
        var normalized = Normalize(path);
        var quoted = ScpClient.Quote(normalized);
        var command = $"LC_ALL=C ls -lAn --time-style=+%s -- {quoted} 2>/dev/null || LC_ALL=C ls -lAn -- {quoted}";
        var (exit, stdout, stderr) = await RunAsync(command, cancellationToken);
        if (exit != 0 && string.IsNullOrWhiteSpace(stdout))
            throw new IOException(Localization.FormatCurrent("i18n.service.file.scp_list_failed", string.IsNullOrWhiteSpace(stderr) ? Localization.FormatCurrent("i18n.service.file.exit_code", exit) : stderr.Trim()));
        return ParseListing(normalized, stdout);
    }

    public static IReadOnlyList<FileEntry> ParseListing(string directory, string output)
    {
        var result = new List<FileEntry>();
        foreach (var raw in output.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.TrimEnd();
            if (line.Length == 0 || line.StartsWith("total ", StringComparison.Ordinal)) continue;
            var fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length < 6) continue;
            var perms = fields[0];
            if (perms.Length < 10 || !(perms[0] is 'd' or 'l' or '-' or 'b' or 'c' or 's' or 'p')) continue;
            if (!long.TryParse(fields[4], out var size)) continue;
            string name;
            DateTimeOffset? modified = null;
            if (long.TryParse(fields[5], out var epoch))
            {
                if (fields.Length < 7) continue;
                name = string.Join(' ', fields.Skip(6));
                try { modified = DateTimeOffset.FromUnixTimeSeconds(epoch); } catch (Exception) { }
            }
            else
            {
                if (fields.Length < 9) continue;
                name = string.Join(' ', fields.Skip(8));
                var dateText = $"{fields[5]} {fields[6]} {fields[7]}";
                if (DateTimeOffset.TryParse(dateText, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AllowWhiteSpaces, out var parsed))
                    modified = parsed;
            }
            if (name is "." or "..") continue;
            if (perms[0] == 'l')
            {
                var arrow = name.IndexOf(" -> ", StringComparison.Ordinal);
                if (arrow >= 0) name = name[..arrow];
            }
            if (name.Length == 0) continue;
            var kind = perms[0] == 'd' ? FileEntryKind.Directory : perms[0] == 'l' ? FileEntryKind.Link : FileEntryKind.File;
            var full = RemotePath.Combine(directory, name);
            result.Add(new FileEntry(name, full, size, kind, perms, modified));
        }
        return result;
    }

    public async Task<bool> ExistsAsync(string path, CancellationToken cancellationToken = default)
    {
        var normalized = Normalize(path);
        if (normalized is "." or "/") return true;
        try
        {
            var parent = Parent(normalized);
            var name = RemotePath.FileName(normalized);
            var entries = await ListAsync(parent, cancellationToken);
            return entries.Any(e => string.Equals(e.Name, name, StringComparison.Ordinal));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
    }

    public async Task CreateDirectoryAsync(string path, CancellationToken cancellationToken = default)
    {
        var (exit, _, stderr) = await RunAsync($"mkdir -p -- {ScpClient.Quote(Normalize(path))}", cancellationToken);
        if (exit != 0) throw new IOException(Localization.FormatCurrent("i18n.service.file.scp_mkdir_failed", stderr.Trim()));
    }

    public async Task RenameAsync(string path, string newName, bool overwrite = false, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(newName) || newName.IndexOfAny(['/', '\\']) >= 0 || newName is "." or "..")
            throw new ArgumentException(Localization.TCurrent("i18n.service.file.invalid_name"));
        var source = Normalize(path);
        var trimmed = newName.Trim();
        var target = Combine(Parent(source), trimmed);
        if (string.Equals(source, target, StringComparison.Ordinal)) return;
        var s = ScpClient.Quote(source);
        var t = ScpClient.Quote(target);
        var command = overwrite
            ? $"if [ -e {t} ] || [ -L {t} ]; then if [ -d {t} ]; then echo \"rename: destination is a directory\" >&2; exit 1; fi; if [ -d {s} ] && [ ! -L {s} ]; then echo \"rename: directory overwrite not supported\" >&2; exit 1; fi; fi; mv -f -- {s} {t}"
            : $"if [ -e {t} ] || [ -L {t} ]; then echo \"rename: destination exists\" >&2; exit 1; fi; mv -- {s} {t}";
        var (exit, _, stderr) = await RunAsync(command, cancellationToken);
        if (exit != 0)
            throw new IOException(Localization.FormatCurrent("i18n.service.file.scp_rename_failed", string.IsNullOrWhiteSpace(stderr) ? Localization.FormatCurrent("i18n.service.file.exit_code", exit) : stderr.Trim()));
    }

    public async Task DeleteAsync(FileEntry entry, CancellationToken cancellationToken = default)
    {
        if (entry.Kind == FileEntryKind.Directory)
        {
            var children = await ListAsync(entry.FullPath, cancellationToken);
            foreach (var child in children) await DeleteAsync(child, cancellationToken);
            var (exit, _, stderr) = await RunAsync($"rmdir -- {ScpClient.Quote(entry.FullPath)}", cancellationToken);
            if (exit != 0) throw new IOException(Localization.FormatCurrent("i18n.service.file.scp_rmdir_failed", stderr.Trim()));
            return;
        }
        var (fileExit, _, fileError) = await RunAsync($"rm -- {ScpClient.Quote(entry.FullPath)}", cancellationToken);
        if (fileExit != 0) throw new IOException(Localization.FormatCurrent("i18n.service.file.scp_rm_failed", fileError.Trim()));
    }

    public async Task UploadAsync(string localPath, string remotePath, Action<long>? progress, CancellationToken cancellationToken = default)
    {
        if (Directory.Exists(localPath))
        {
            var target = Normalize(remotePath);
            await CreateDirectoryAsync(target, cancellationToken);
            foreach (var file in Directory.EnumerateFiles(localPath, "*", SearchOption.AllDirectories))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var relative = Path.GetRelativePath(localPath, file).Replace('\\', '/');
                var remoteFile = RemotePath.Combine(target, relative);
                var dir = Parent(remoteFile);
                if (dir != target) await CreateDirectoryAsync(dir, cancellationToken);
                await _scp.UploadFileAsync(file, remoteFile, cancellationToken, null);
            }
            progress?.Invoke(new DirectoryInfo(localPath).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length));
            return;
        }
        await _scp.UploadFileAsync(localPath, Normalize(remotePath), cancellationToken, progress);
    }

    public async Task UploadAtomicAsync(string localPath, string remotePath, Action<long>? progress, CancellationToken cancellationToken = default)
    {
        if (Directory.Exists(localPath)) { await UploadAsync(localPath, remotePath, progress, cancellationToken); return; }
        var target = Normalize(remotePath);
        var partial = target + ".attoy-part-" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            await _scp.UploadFileAsync(localPath, partial, cancellationToken, progress);
            await RenameAsync(partial, Path.GetFileName(target), overwrite: true, cancellationToken);
        }
        catch
        {
            try { await RunAsync($"rm -f -- {ScpClient.Quote(partial)}", cancellationToken); } catch (Exception) { }
            throw;
        }
    }

    public async Task DownloadAsync(string remotePath, string localPath, Action<long>? progress, CancellationToken cancellationToken = default)
    {
        await _scp.DownloadFileAsync(Normalize(remotePath), localPath, cancellationToken, progress);
    }

    public Task UploadResumableAsync(string localPath, string remotePath, string partialPath, Action<long>? progress, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException(Localization.TCurrent("i18n.service.file.scp_resume_unsupported"));

    public Task DownloadResumableAsync(string remotePath, string localPath, string partialPath, Action<long>? progress, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException(Localization.TCurrent("i18n.service.file.scp_resume_unsupported"));

    public async Task SetPermissionsAsync(string path, string permissions, CancellationToken cancellationToken = default)
    {
        var mode = (int)UnixPermissionParser.ParseMode(permissions) & 0x1FF;
        var octal = Convert.ToString(mode, 8).PadLeft(4, '0');
        var quoted = ScpClient.Quote(Normalize(path));
        var (exit, _, stderr) = await RunAsync($"chmod {octal} -- {quoted}", cancellationToken);
        if (exit != 0)
        {
            // BSD/macOS chmod does not accept the -- separator.
            var (fallbackExit, _, fallbackError) = await RunAsync($"chmod {octal} {quoted}", cancellationToken);
            if (fallbackExit != 0) throw new IOException(Localization.FormatCurrent("i18n.service.file.scp_chmod_failed", string.IsNullOrWhiteSpace(fallbackError) ? stderr.Trim() : fallbackError.Trim()));
        }
    }

    public Task SetOwnerAsync(string path, string owner, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException(Localization.TCurrent("i18n.service.file.scp_chown_unsupported"));

    public async Task CreateFileAsync(string path, CancellationToken cancellationToken = default)
    {
        var normalized = Normalize(path);
        var quoted = ScpClient.Quote(normalized);
        var command = $"if [ -e {quoted} ] || [ -L {quoted} ]; then echo '目标已存在' >&2; exit 1; fi; : > {quoted}";
        var (exit, _, stderr) = await RunAsync(command, cancellationToken);
        if (exit != 0)
            throw new IOException(Localization.FormatCurrent("i18n.service.file.scp_create_failed", string.IsNullOrWhiteSpace(stderr) ? Localization.FormatCurrent("i18n.service.file.exit_code", exit) : stderr.Trim()));
    }

    private IRemoteCommandExecutor ArchiveExecutor() => new SshRemoteCommandExecutor(_session);

    public Task CreateArchiveAsync(string archivePath, IReadOnlyList<FileEntry> entries, ArchiveFormat format, CancellationToken cancellationToken = default) =>
        FileArchiveRemoteOperations.CreateAsync(ArchiveExecutor(), this, archivePath, entries, format, cancellationToken);

    public Task ExtractArchiveAsync(string archivePath, string destinationDirectory, ArchiveFormat format, CancellationToken cancellationToken = default) =>
        FileArchiveRemoteOperations.ExtractAsync(ArchiveExecutor(), this, archivePath, destinationDirectory, format, cancellationToken);
}
