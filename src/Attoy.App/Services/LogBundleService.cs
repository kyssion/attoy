using System.IO.Compression;
using System.Text;

namespace Attoy.App.Services;

/// <summary>Bundles redacted diagnostics and rotated application logs into a shareable zip.</summary>
public static class LogBundleService
{
    public static string ExportZip(string logDirectory, string diagnosticsText, string destinationPath, int maxLogFiles = 20)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        var outPath = Path.GetFullPath(destinationPath);
        var dir = Path.GetDirectoryName(outPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var temp = outPath + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var stream = File.Create(temp))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                var report = archive.CreateEntry("diagnostics.txt", CompressionLevel.Optimal);
                using (var writer = new StreamWriter(report.Open(), new UTF8Encoding(false)))
                    writer.Write(diagnosticsText ?? string.Empty);
                if (!string.IsNullOrWhiteSpace(logDirectory) && Directory.Exists(logDirectory))
                {
                    var logs = Directory.EnumerateFiles(logDirectory, "*.log", SearchOption.TopDirectoryOnly)
                        .OrderByDescending(File.GetLastWriteTimeUtc)
                        .Take(Math.Max(1, maxLogFiles))
                        .ToList();
                    foreach (var file in logs)
                    {
                        var entry = archive.CreateEntry("logs/" + Path.GetFileName(file), CompressionLevel.Optimal);
                        using var output = entry.Open();
                        using var input = File.OpenRead(file);
                        input.CopyTo(output);
                    }
                }
            }
            File.Move(temp, outPath, overwrite: true);
            return outPath;
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { }
        }
    }
}
