using System.Text;
using Attoy.Protocols.Ssh;

namespace Attoy.App.Services;

public sealed record SudoCommandResult(int ExitCode, byte[] Output, string StandardError, bool Truncated);

/// <summary>Executes one fixed sudo command, optionally feeding a password on stdin.</summary>
public interface ISudoCommandExecutor
{
    Task<SudoCommandResult> RunAsync(string command, byte[]? stdin, int maxOutputBytes, CancellationToken cancellationToken = default);
}

/// <summary>Production sudo executor over an SSH exec channel; password travels only over stdin.</summary>
public sealed class SshSudoCommandExecutor : ISudoCommandExecutor
{
    private readonly ISshSession _session;

    public SshSudoCommandExecutor(ISshSession session) =>
        _session = session ?? throw new ArgumentNullException(nameof(session));

    public async Task<SudoCommandResult> RunAsync(string command, byte[]? stdin, int maxOutputBytes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (maxOutputBytes <= 0) throw new ArgumentOutOfRangeException(nameof(maxOutputBytes));
        using var process = await _session.OpenExecAsync(command, cancellationToken).ConfigureAwait(false);
        using var registration = cancellationToken.Register(static state =>
        {
            try { ((SshExecProcess)state!).Dispose(); } catch (Exception) { }
        }, process);
        if (stdin is { Length: > 0 })
        {
            try
            {
                await process.StandardInput.WriteAsync(stdin, cancellationToken).ConfigureAwait(false);
                await process.StandardInput.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested) { }
        }
        try { process.WriteEof(); } catch (Exception) { }

        using var output = new MemoryStream();
        var buffer = new byte[8192];
        var truncated = false;
        while (true)
        {
            var read = await process.StandardOutput.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read <= 0) break;
            if (output.Length + read > maxOutputBytes)
            {
                var room = (int)Math.Max(0, maxOutputBytes - output.Length);
                if (room > 0) output.Write(buffer, 0, room);
                truncated = true;
                try { process.Dispose(); } catch (Exception) { }
                break;
            }
            output.Write(buffer, 0, read);
        }
        if (truncated) return new SudoCommandResult(-1, output.ToArray(), process.StandardError, true);
        var exitCode = await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        return new SudoCommandResult(exitCode, output.ToArray(), process.StandardError, false);
    }
}

/// <summary>
/// Restricted sudo file backend: list, read/download, mkdir, touch, delete, rename with fixed commands.
/// Upload/file-writing is intentionally unsupported in this first version; passwords stay in memory only.
/// </summary>
public sealed class SudoFileBackend : IFileBackend
{
    public const int MaxOutputBytes = 64 * 1024 * 1024;
    private readonly ISudoCommandExecutor _executor;
    private readonly byte[] _stdin;

    public SudoFileBackend(ISudoCommandExecutor executor, string password)
    {
        _executor = executor ?? throw new ArgumentNullException(nameof(executor));
        if (string.IsNullOrEmpty(password)) throw new ArgumentException(Localization.TCurrent("i18n.service.sudo.password_empty"), nameof(password));
        _stdin = Encoding.UTF8.GetBytes(password + "\n");
    }

    public bool IsRemote => true;
    public string Normalize(string path) => RemotePath.Normalize(path);
    public string Combine(string directory, string name) => RemotePath.Combine(directory, name);
    public string Parent(string path) => RemotePath.Parent(path);

    private Task<SudoCommandResult> RunAsync(string command, int maxOutputBytes, CancellationToken cancellationToken) =>
        _executor.RunAsync("sudo -S -p '' -- " + command, _stdin, maxOutputBytes, cancellationToken);

    public async Task<IReadOnlyList<FileEntry>> ListAsync(string path, CancellationToken cancellationToken = default)
    {
        var normalized = Normalize(path);
        var quoted = Quote(normalized);
        var script = $"LC_ALL=C ls -lAn --time-style=+%s -- {quoted} 2>/dev/null || LC_ALL=C ls -lAn -- {quoted}";
        var result = await RunAsync($"sh -c {Quote(script)}", 2 * 1024 * 1024, cancellationToken).ConfigureAwait(false);
        EnsureSuccess(result, Localization.TCurrent("i18n.service.sudo.action_list"));
        return ScpFileBackend.ParseListing(normalized, Encoding.UTF8.GetString(result.Output));
    }

    public async Task<bool> ExistsAsync(string path, CancellationToken cancellationToken = default)
    {
        var normalized = Normalize(path);
        if (normalized is "." or "/") return true;
        try
        {
            var entries = await ListAsync(Parent(normalized), cancellationToken).ConfigureAwait(false);
            var name = RemotePath.FileName(normalized);
            return entries.Any(entry => string.Equals(entry.Name, name, StringComparison.Ordinal));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
    }

    public async Task CreateDirectoryAsync(string path, CancellationToken cancellationToken = default)
    {
        var result = await RunAsync($"mkdir -p -- {Quote(Normalize(path))}", 64 * 1024, cancellationToken).ConfigureAwait(false);
        EnsureSuccess(result, Localization.TCurrent("i18n.service.sudo.action_mkdir"));
    }

    public async Task DeleteAsync(FileEntry entry, CancellationToken cancellationToken = default)
    {
        var normalized = Normalize(entry.FullPath);
        if (normalized is "/" or ".") throw new IOException(Localization.TCurrent("i18n.service.sudo.refuse_delete_root"));
        var result = await RunAsync($"rm -rf -- {Quote(normalized)}", 64 * 1024, cancellationToken).ConfigureAwait(false);
        EnsureSuccess(result, Localization.TCurrent("i18n.service.sudo.action_delete"));
    }

    public async Task RenameAsync(string path, string newName, bool overwrite = false, CancellationToken cancellationToken = default)
    {
        var trimmed = (newName ?? string.Empty).Trim();
        FileNameValidator.Validate(trimmed);
        var source = Normalize(path);
        var parent = Parent(source);
        var target = Combine(parent, trimmed);
        if (string.Equals(source, target, StringComparison.Ordinal)) return;
        var entries = await ListAsync(parent, cancellationToken).ConfigureAwait(false);
        var targetEntry = entries.FirstOrDefault(entry => string.Equals(entry.Name, RemotePath.FileName(target), StringComparison.Ordinal));
        if (targetEntry is not null)
        {
            if (!overwrite) throw new IOException(Localization.FormatCurrent("i18n.service.file.target_exists", trimmed));
            if (targetEntry.Kind == FileEntryKind.Directory)
                throw new IOException(Localization.FormatCurrent("i18n.service.file.target_dir_exists_no_overwrite", trimmed));
            var sourceEntry = entries.FirstOrDefault(entry => string.Equals(entry.Name, RemotePath.FileName(source), StringComparison.Ordinal));
            if (sourceEntry?.Kind == FileEntryKind.Directory)
                throw new IOException(Localization.FormatCurrent("i18n.service.file.dir_rename_no_overwrite", trimmed));
            await DeleteAsync(targetEntry, cancellationToken).ConfigureAwait(false);
        }
        var result = await RunAsync($"mv -- {Quote(source)} {Quote(target)}", 64 * 1024, cancellationToken).ConfigureAwait(false);
        EnsureSuccess(result, Localization.TCurrent("i18n.service.sudo.action_rename"));
    }

    public async Task DownloadAsync(string remotePath, string localPath, Action<long>? progress, CancellationToken cancellationToken = default)
    {
        var result = await RunAsync($"cat -- {Quote(Normalize(remotePath))}", MaxOutputBytes, cancellationToken).ConfigureAwait(false);
        EnsureSuccess(result, Localization.TCurrent("i18n.service.sudo.action_read"));
        var directory = Path.GetDirectoryName(localPath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        await File.WriteAllBytesAsync(localPath, result.Output, cancellationToken).ConfigureAwait(false);
        progress?.Invoke(result.Output.LongLength);
    }

    public Task UploadAsync(string localPath, string remotePath, Action<long>? progress, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException(Localization.TCurrent("i18n.service.sudo.upload_unsupported"));

    public async Task CreateFileAsync(string path, CancellationToken cancellationToken = default)
    {
        var normalized = Normalize(path);
        var quoted = Quote(normalized);
        var script = $"if [ -e {quoted} ] || [ -L {quoted} ]; then exit 17; fi; : > {quoted}";
        var result = await RunAsync($"sh -c {Quote(script)}", 64 * 1024, cancellationToken).ConfigureAwait(false);
        if (result.ExitCode == 17) throw new IOException(Localization.FormatCurrent("i18n.service.file.target_exists", RemotePath.FileName(normalized)));
        EnsureSuccess(result, Localization.TCurrent("i18n.service.sudo.action_create"));
    }

    private static void EnsureSuccess(SudoCommandResult result, string action)
    {
        if (result.Truncated) throw new IOException(Localization.FormatCurrent("i18n.service.sudo.failed_truncated", action));
        if (result.ExitCode != 0)
        {
            var error = string.IsNullOrWhiteSpace(result.StandardError)
                ? Localization.FormatCurrent("i18n.service.file.exit_code", result.ExitCode)
                : result.StandardError.Trim();
            throw new IOException(Localization.FormatCurrent("i18n.service.sudo.failed", action, error));
        }
    }

    private static string Quote(string value) => "'" + (value ?? string.Empty).Replace("'", "'\\''") + "'";
}
