using System.IO;

namespace Attoy.App.Services;

public sealed record FileSearchResult(IReadOnlyList<FileEntry> Matches, int Scanned, int Directories, bool Truncated, IReadOnlyList<string> Errors);

/// <summary>
/// Bounded recursive file-name search over a backend (local or SFTP).
/// Limits: 200k scanned entries, depth 32, 5000 matches; never follows symlinks;
/// skips /proc, /sys and /dev when searching from a filesystem root.
/// </summary>
public static class FileSearchService
{
    public const int MaxScanned = 200_000;
    public const int MaxDepth = 32;
    public const int MaxMatches = 5000;

    public static async Task<FileSearchResult> SearchAsync(IFileBackend backend, string rootPath, string query,
        bool includeHidden = false, CancellationToken cancellationToken = default,
        Action<int, int>? progress = null)
    {
        var matches = new List<FileEntry>();
        var errors = new List<string>();
        var normalizedRoot = backend.Normalize(rootPath);
        var trimmed = (query ?? string.Empty).Trim();
        if (trimmed.Length == 0) return new FileSearchResult(matches, 0, 0, false, errors);
        var queue = new Queue<(string Path, int Depth)>();
        queue.Enqueue((normalizedRoot, 0));
        var scanned = 0;
        var directories = 0;
        var truncated = false;
        var skipRoots = IsFilesystemRoot(normalizedRoot) ? new HashSet<string>(StringComparer.Ordinal) { "/proc", "/sys", "/dev" } : null;

        while (queue.Count > 0 && !truncated)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (directory, depth) = queue.Dequeue();
            IReadOnlyList<FileEntry> entries;
            try { entries = await backend.ListAsync(directory, cancellationToken); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (errors.Count < 20) errors.Add($"{directory}: {ex.Message}");
                continue;
            }
            directories++;
            foreach (var entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (entry.Name is "." or "..") continue;
                scanned++;
                if (scanned > MaxScanned) { truncated = true; break; }
                var hidden = entry.Name.StartsWith('.');
                var matchesName = entry.Name.Contains(trimmed, StringComparison.OrdinalIgnoreCase);
                if (matchesName && (includeHidden || !hidden))
                {
                    matches.Add(entry);
                    if (matches.Count >= MaxMatches) { truncated = true; break; }
                }
                if (entry.Kind == FileEntryKind.Directory && depth < MaxDepth && (includeHidden || !entry.Name.StartsWith('.')))
                {
                    if (skipRoots is not null && skipRoots.Contains(entry.FullPath)) continue;
                    queue.Enqueue((entry.FullPath, depth + 1));
                }
                // Symlinks are never followed.
            }
            if (scanned % 200 == 0) progress?.Invoke(scanned, matches.Count);
        }
        progress?.Invoke(scanned, matches.Count);
        return new FileSearchResult(matches, scanned, directories, truncated, errors);
    }

    private static bool IsFilesystemRoot(string path) =>
        path is "/" or "\\" || (path.Length == 3 && char.IsLetter(path[0]) && path[1] == ':' && (path[2] == '\\' || path[2] == '/'));
}

/// <summary>Plans local download destinations, optionally grouped by server address and local date.</summary>
public static class DownloadArchivePlanner
{
    public static string Plan(string baseDirectory, string? serverAddress, DateTime localDate, bool archiveByServerAndDate)
    {
        if (!archiveByServerAndDate || string.IsNullOrWhiteSpace(serverAddress)) return baseDirectory;
        var server = SanitizeSegment(serverAddress.Trim());
        if (server.Length == 0) return baseDirectory;
        return Path.Combine(baseDirectory, server, localDate.ToString("yyyy-MM-dd"));
    }

    public static string SanitizeSegment(string value)
    {
        var chars = value.Select(ch => char.IsLetterOrDigit(ch) || ch is '.' or '-' or '_' ? ch : '_').ToArray();
        var result = new string(chars).Trim('_', '.');
        if (result.Length > 80) result = result[..80];
        return result;
    }
}

/// <summary>Auto-trust policy for unknown host keys (accept-new). Changed/revoked keys are never auto-trusted.</summary>
public static class HostKeyPolicy
{
    public static bool ShouldAutoTrust(bool acceptNew, bool statusIsUnknown) => acceptNew && statusIsUnknown;
}


/// <summary>Builds a safe single-line `cd --` command for the terminal to follow a folder.</summary>
public static class TerminalCdCommand
{
    public static string Build(string path)
    {
        var normalized = (path ?? string.Empty).Split(['\r', '\n'], 2)[0];
        var escaped = normalized.Replace("'", "'\\''");
        return $"cd -- '{escaped}'";
    }
}
