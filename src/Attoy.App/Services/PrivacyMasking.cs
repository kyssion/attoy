namespace Attoy.App.Services;

public static class PrivacyMasking
{
    public static string Mask(string? value)
    {
        var text = (value ?? string.Empty).Trim();
        if (text.Length == 0) return string.Empty;
        if (text.Length <= 2) return new string('•', text.Length);
        return text[..1] + new string('•', Math.Min(6, text.Length - 2)) + text[^1];
    }
}

public static class LogRetentionService
{
    public static int Prune(string? directory, int retentionDays, DateTimeOffset? now = null)
    {
        if (string.IsNullOrWhiteSpace(directory) || retentionDays <= 0 || !Directory.Exists(directory)) return 0;
        var cutoff = (now ?? DateTimeOffset.UtcNow).AddDays(-retentionDays);
        var removed = 0;
        foreach (var file in Directory.EnumerateFiles(directory, "*.log", SearchOption.TopDirectoryOnly))
        {
            try
            {
                if (File.GetLastWriteTimeUtc(file) < cutoff.UtcDateTime) { File.Delete(file); removed++; }
            }
            catch (Exception) { }
        }
        return removed;
    }

    /// <summary>Deletes active/rotated application logs and crash logs in the directory.</summary>
    public static int Clear(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) return 0;
        var removed = 0;
        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly))
        {
            var name = Path.GetFileName(file);
            if (!(name.Equals("attoy.log", StringComparison.OrdinalIgnoreCase) ||
                  (name.StartsWith("attoy.", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".log", StringComparison.OrdinalIgnoreCase)) ||
                  name.StartsWith("crash-", StringComparison.OrdinalIgnoreCase))) continue;
            try { File.Delete(file); removed++; }
            catch (Exception) { }
        }
        return removed;
    }
}
