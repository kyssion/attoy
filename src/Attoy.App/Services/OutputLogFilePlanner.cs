namespace Attoy.App.Services;

/// <summary>Resolves configured output-log directories and unique timestamped file names.</summary>
public static class OutputLogFilePlanner
{
    public static string ResolveDirectory(string dataDirectory, string? configured)
    {
        if (string.IsNullOrWhiteSpace(dataDirectory)) throw new ArgumentException("data directory is required", nameof(dataDirectory));
        var trimmed = (configured ?? string.Empty).Trim();
        if (trimmed.Length == 0) return Path.Combine(Path.GetFullPath(dataDirectory), "logs");
        if (trimmed.Length > 1024 || trimmed.Any(char.IsControl))
            throw new ArgumentException(Localization.TCurrent("i18n.service.output_log.invalid_directory"), nameof(configured));
        return Path.GetFullPath(Path.IsPathRooted(trimmed) ? trimmed : Path.Combine(dataDirectory, trimmed));
    }

    public static string NextPath(string directory, DateTimeOffset localNow)
    {
        if (string.IsNullOrWhiteSpace(directory)) throw new ArgumentException("log directory is required", nameof(directory));
        var resolved = Path.GetFullPath(directory);
        Directory.CreateDirectory(resolved);
        var stem = $"terminal-{localNow:yyyyMMdd-HHmmss}";
        var path = Path.Combine(resolved, stem + ".log");
        for (var index = 2; File.Exists(path); index++)
            path = Path.Combine(resolved, $"{stem}-{index}.log");
        return path;
    }
}
