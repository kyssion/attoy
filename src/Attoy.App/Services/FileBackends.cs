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
        CopyLocalAsync(localPath, remotePath, progress, cancellationToken);

    public Task DownloadAsync(string remotePath, string localPath, Action<long>? progress, CancellationToken cancellationToken = default) =>
        CopyLocalAsync(remotePath, localPath, progress, cancellationToken);

    private static async Task CopyLocalAsync(string sourcePath, string targetPath, Action<long>? progress, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        var temp = targetPath + ".attoy-part-" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            long total = 0;
            await using (var source = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true))
            await using (var target = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true))
            {
                var buffer = new byte[65536];
                int read;
                while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    total += read;
                    progress?.Invoke(total);
                }
                await target.FlushAsync(cancellationToken);
            }
            File.Move(temp, targetPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                try { File.Delete(temp); } catch (IOException) { }
            }
        }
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

    public async Task UploadAsync(string localPath, string remotePath, Action<long>? progress, CancellationToken cancellationToken = default)
    {
        var target = Normalize(remotePath);
        var temp = target + ".attoy-part-" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            await _client.UploadFileAsync(localPath, temp, overwrite: false, progress, cancellationToken);
            try
            {
                await _client.RenameAsync(temp, target, cancellationToken);
            }
            catch
            {
                if (await ExistsAsync(target, cancellationToken))
                    await _client.DeleteFileAsync(target, cancellationToken);
                await _client.RenameAsync(temp, target, cancellationToken);
            }
        }
        catch
        {
            try
            {
                if (await ExistsAsync(temp, CancellationToken.None))
                    await _client.DeleteFileAsync(temp, CancellationToken.None);
            }
            catch (Exception) { }
            throw;
        }
    }

    public async Task DownloadAsync(string remotePath, string localPath, Action<long>? progress, CancellationToken cancellationToken = default)
    {
        var directory = Path.GetDirectoryName(localPath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        var temp = localPath + ".attoy-part-" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            await _client.DownloadFileAsync(Normalize(remotePath), temp, overwrite: false, progress, cancellationToken);
            File.Move(temp, localPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                try { File.Delete(temp); } catch (IOException) { }
            }
        }
    }
}
