using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace Attoy.App.Services;

public enum ExternalApplyKind
{
    Applied,
    NoChanges,
    Conflict,
}

public sealed record ExternalApplyResult(ExternalApplyKind Kind, int Bytes, string Message);

public sealed record ExternalEditorCommand(string FileName, IReadOnlyList<string> Arguments);

/// <summary>
/// Stages a private temporary copy for an external editor, watches debounced changes and
/// applies them back only after hash checks against the staged baseline.
/// </summary>
public sealed class ExternalEditorSession : IDisposable
{
    public const int MaxStageBytes = 50 * 1024 * 1024;
    private string _baselineHash;
    private string _lastKnownHash;
    private bool _disposed;

    private ExternalEditorSession(IFileBackend backend, FileEntry entry, string tempDirectory, string tempFilePath, string hash)
    {
        Backend = backend;
        Entry = entry;
        TempDirectory = tempDirectory;
        TempFilePath = tempFilePath;
        _baselineHash = hash;
        _lastKnownHash = hash;
    }

    public IFileBackend Backend { get; }
    public FileEntry Entry { get; }
    public string TempDirectory { get; }
    public string TempFilePath { get; }

    public static async Task<ExternalEditorSession> StageAsync(IFileBackend backend, FileEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(backend);
        ArgumentNullException.ThrowIfNull(entry);
        var directory = Path.Combine(Path.GetTempPath(), "attoy-extedit-" + Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(directory);
        if (!OperatingSystem.IsWindows())
        {
            try { File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
            catch (Exception) { }
        }
        var safeName = Path.GetFileName(entry.Name.Replace('\\', '/'));
        if (string.IsNullOrWhiteSpace(safeName) || safeName is "." or ".." || safeName.IndexOfAny(['/', '\0']) >= 0)
            safeName = "file.txt";
        var tempFilePath = Path.Combine(directory, safeName);
        try
        {
            await backend.DownloadAsync(entry.FullPath, tempFilePath, null, cancellationToken);
            var info = new FileInfo(tempFilePath);
            if (info.Length > MaxStageBytes)
                throw new IOException(Localization.FormatCurrent("i18n.service.external_editor.file_too_large", info.Length / 1024.0 / 1024.0, MaxStageBytes / 1024 / 1024));
            if (!OperatingSystem.IsWindows())
            {
                try { File.SetUnixFileMode(tempFilePath, UnixFileMode.UserRead | UnixFileMode.UserWrite); }
                catch (Exception) { }
            }
            var bytes = await File.ReadAllBytesAsync(tempFilePath, cancellationToken);
            if (TextFileCodec.LooksBinary(bytes))
                throw new InvalidDataException(Localization.TCurrent("i18n.service.external_editor.binary_unsupported"));
            var hash = Hash(bytes);
            return new ExternalEditorSession(backend, entry, directory, tempFilePath, hash);
        }
        catch
        {
            try { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); } catch (Exception) { }
            throw;
        }
    }

    public async Task<bool> WaitForChangeAsync(TimeSpan quietPeriod, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = await TryHashAsync(cancellationToken);
            if (current is not null && !string.Equals(current, _lastKnownHash, StringComparison.Ordinal))
            {
                var pending = current;
                var stableSince = DateTime.UtcNow;
                while (true)
                {
                    await Task.Delay(50, cancellationToken);
                    var next = await TryHashAsync(cancellationToken);
                    if (next is not null && !string.Equals(next, pending, StringComparison.Ordinal))
                    {
                        pending = next;
                        stableSince = DateTime.UtcNow;
                        continue;
                    }
                    if (DateTime.UtcNow - stableSince >= quietPeriod)
                    {
                        _lastKnownHash = pending!;
                        return true;
                    }
                }
            }
            await Task.Delay(100, cancellationToken);
        }
    }

    public async Task<ExternalApplyResult> ApplyAsync(bool force = false, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!File.Exists(TempFilePath))
            throw new FileNotFoundException(Localization.TCurrent("i18n.service.external_editor.temp_missing"), TempFilePath);
        var bytes = await File.ReadAllBytesAsync(TempFilePath, cancellationToken);
        var hash = Hash(bytes);
        if (string.Equals(hash, _baselineHash, StringComparison.Ordinal))
            return new ExternalApplyResult(ExternalApplyKind.NoChanges, 0, Localization.TCurrent("i18n.service.external_editor.no_changes"));
        if (!force)
        {
            var current = Path.Combine(TempDirectory, ".attoy-remote-check-" + Guid.NewGuid().ToString("N")[..8]);
            try
            {
                await Backend.DownloadAsync(Entry.FullPath, current, null, cancellationToken);
                var remoteBytes = await File.ReadAllBytesAsync(current, cancellationToken);
                if (!string.Equals(Hash(remoteBytes), _baselineHash, StringComparison.Ordinal))
                    return new ExternalApplyResult(ExternalApplyKind.Conflict, 0, Localization.TCurrent("i18n.service.external_editor.conflict"));
            }
            finally
            {
                try { if (File.Exists(current)) File.Delete(current); } catch (IOException) { }
            }
        }
        await Backend.UploadAsync(TempFilePath, Entry.FullPath, null, cancellationToken);
        _baselineHash = hash;
        _lastKnownHash = hash;
        return new ExternalApplyResult(ExternalApplyKind.Applied, bytes.Length, Localization.FormatCurrent("i18n.service.external_editor.applied", bytes.Length));
    }

    private async Task<string?> TryHashAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (!File.Exists(TempFilePath)) return null;
            var bytes = await File.ReadAllBytesAsync(TempFilePath, cancellationToken);
            return Hash(bytes);
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { if (Directory.Exists(TempDirectory)) Directory.Delete(TempDirectory, recursive: true); }
        catch (Exception) { }
    }
}

/// <summary>Resolves external editor presets/custom commands without invoking a shell.</summary>
public static class ExternalEditorService
{
    public const string DefaultChoice = "system";

    public static string DefaultEditorChoice()
    {
        if (FindOnPath("code") is not null) return "vscode";
        if (FindOnPath("zed") is not null) return "zed";
        return DefaultChoice;
    }

    public static ExternalEditorCommand ResolveCommand(string? choice, string filePath)
    {
        var value = (choice ?? string.Empty).Trim();
        if (value.Length == 0 || value.Equals("system", StringComparison.OrdinalIgnoreCase))
            return SystemCommand(filePath);
        if (value.Equals("vscode", StringComparison.OrdinalIgnoreCase) || value.Equals("code", StringComparison.OrdinalIgnoreCase))
            return new ExternalEditorCommand("code", ["--wait", filePath]);
        if (value.Equals("zed", StringComparison.OrdinalIgnoreCase))
            return new ExternalEditorCommand("zed", [filePath]);
        var parts = SplitCommandLine(value);
        if (parts.Count == 0) throw new ArgumentException(Localization.TCurrent("i18n.service.external_editor.command_empty"));
        var arguments = new List<string>();
        var replaced = false;
        for (var i = 1; i < parts.Count; i++)
        {
            if (parts[i].Contains("{file}", StringComparison.Ordinal))
            {
                arguments.Add(parts[i].Replace("{file}", filePath, StringComparison.Ordinal));
                replaced = true;
            }
            else
            {
                arguments.Add(parts[i]);
            }
        }
        if (!replaced) arguments.Add(filePath);
        return new ExternalEditorCommand(parts[0], arguments);
    }

    public static Task LaunchAsync(string? choice, string filePath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var command = ResolveCommand(choice, filePath);
        var info = new ProcessStartInfo(command.FileName) { UseShellExecute = false };
        foreach (var argument in command.Arguments) info.ArgumentList.Add(argument);
        try
        {
            using var process = Process.Start(info) ?? throw new InvalidOperationException(Localization.FormatCurrent("i18n.service.external_editor.launch_failed", command.FileName));
            return Task.CompletedTask;
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException(Localization.FormatCurrent("i18n.service.external_editor.launch_failed_detail", command.FileName, ex.Message), ex);
        }
    }

    internal static IReadOnlyList<string> SplitCommandLine(string command)
    {
        var result = new List<string>();
        var current = new StringBuilder();
        var inSingle = false;
        var inDouble = false;
        var hasToken = false;
        for (var i = 0; i < command.Length; i++)
        {
            var ch = command[i];
            if (ch == '\'' && !inDouble)
            {
                inSingle = !inSingle;
                hasToken = true;
                continue;
            }
            if (ch == '"' && !inSingle)
            {
                inDouble = !inDouble;
                hasToken = true;
                continue;
            }
            if (ch == '\\' && inDouble && i + 1 < command.Length)
            {
                current.Append(command[++i]);
                hasToken = true;
                continue;
            }
            if (char.IsWhiteSpace(ch) && !inSingle && !inDouble)
            {
                if (hasToken)
                {
                    result.Add(current.ToString());
                    current.Clear();
                    hasToken = false;
                }
                continue;
            }
            current.Append(ch);
            hasToken = true;
        }
        if (hasToken) result.Add(current.ToString());
        return result;
    }

    private static ExternalEditorCommand SystemCommand(string filePath)
    {
        if (OperatingSystem.IsMacOS()) return new ExternalEditorCommand("/usr/bin/open", [filePath]);
        if (OperatingSystem.IsWindows()) return new ExternalEditorCommand("explorer.exe", [filePath]);
        return new ExternalEditorCommand("xdg-open", [filePath]);
    }

    private static string? FindOnPath(string executable)
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(directory, executable);
            if (File.Exists(candidate)) return candidate;
            if (OperatingSystem.IsWindows())
            {
                foreach (var extension in new[] { ".exe", ".cmd", ".bat" })
                    if (File.Exists(candidate + extension)) return candidate + extension;
            }
        }
        return null;
    }
}
