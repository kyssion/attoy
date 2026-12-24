using System.Security.Cryptography;
using Attoy.Protocols.Ssh;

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
    Task RenameAsync(string path, string newName, CancellationToken cancellationToken = default);
    Task DeleteAsync(FileEntry entry, CancellationToken cancellationToken = default);
    /// <summary>Copies a local source file to the target represented by this backend (local copy or SFTP upload).</summary>
    Task UploadAsync(string localPath, string remotePath, Action<long>? progress, CancellationToken cancellationToken = default);
    /// <summary>Copies a source represented by this backend (remote download or local copy) to a local path.</summary>
    Task DownloadAsync(string remotePath, string localPath, Action<long>? progress, CancellationToken cancellationToken = default);
    /// <summary>Upload with a stable partial path and prefix-validated resume from an existing partial file.</summary>
    Task UploadResumableAsync(string localPath, string remotePath, string partialPath, Action<long>? progress, CancellationToken cancellationToken = default) =>
        UploadAsync(localPath, remotePath, progress, cancellationToken);
    /// <summary>Download with a stable partial path and prefix-validated resume from an existing partial file.</summary>
    Task DownloadResumableAsync(string remotePath, string localPath, string partialPath, Action<long>? progress, CancellationToken cancellationToken = default) =>
        DownloadAsync(remotePath, localPath, progress, cancellationToken);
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
        Task.FromResult(File.Exists(path) || Directory.Exists(path));

    public Task CreateDirectoryAsync(string path, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(path);
        return Task.CompletedTask;
    }

    public Task RenameAsync(string path, string newName, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(newName) || newName.IndexOfAny(['/', '\\']) >= 0 || newName is "." or "..")
            throw new ArgumentException("名称无效");
        var target = Combine(Parent(path), newName.Trim());
        if (File.Exists(target) || Directory.Exists(target))
            throw new IOException("目标已存在：" + newName);
        if (Directory.Exists(path)) Directory.Move(path, target);
        else File.Move(path, target);
        return Task.CompletedTask;
    }

    public Task DeleteAsync(FileEntry entry, CancellationToken cancellationToken = default)
    {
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

    public SftpFileBackend(SshSftpClient client) => _client = client;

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
            var fullPath = normalizedEntryPath.StartsWith('/') ? Normalize(normalizedEntryPath) : Combine(normalized, name);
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

    public async Task RenameAsync(string path, string newName, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(newName) || newName.IndexOfAny(['/', '\\']) >= 0 || newName is "." or "..")
            throw new ArgumentException("名称无效");
        await _client.RenameAsync(Normalize(path), Combine(Parent(path), newName.Trim()), cancellationToken);
    }

    public async Task DeleteAsync(FileEntry entry, CancellationToken cancellationToken = default)
    {
        if (entry.Kind == FileEntryKind.Directory)
            await _client.DeleteDirectoryAsync(entry.FullPath, recursive: true, cancellationToken);
        else
            await _client.DeleteFileAsync(entry.FullPath, cancellationToken);
    }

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
        catch
        {
            if (await ExistsAsync(target, cancellationToken))
                await _client.DeleteFileAsync(target, cancellationToken);
            await _client.RenameAsync(partial, target, cancellationToken);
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
