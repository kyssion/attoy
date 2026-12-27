namespace Attoy.App.Services;

/// <summary>Resolves local file paths that can be exposed as OS file-drag items.</summary>
public static class LocalFileDrag
{
    public static IReadOnlyList<string> ResolvePaths(IFileBackend backend, IEnumerable<FileEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(backend);
        if (backend.IsRemote) return [];
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (entry is null) continue;
            string normalized;
            try { normalized = backend.Normalize(entry.FullPath); }
            catch (Exception) { continue; }
            if (!File.Exists(normalized) && !Directory.Exists(normalized)) continue;
            if (seen.Add(normalized)) result.Add(normalized);
        }
        return result;
    }
}
