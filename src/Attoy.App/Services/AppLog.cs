using System.Text;
using System.Text.RegularExpressions;

namespace Attoy.App.Services;

/// <summary>
/// Lightweight process-wide file log with size rotation and secret redaction.
/// Writes to &lt;data-dir&gt;/logs/attoy.log. Logging must never break the app.
/// </summary>
public static partial class AppLog
{
    private const int DefaultMaxBytes = 2 * 1024 * 1024;
    private const int DefaultMaxFiles = 3;
    private static readonly object Sync = new();
    private static string? _logDirectory;
    private static string? _logFilePath;
    private static int _maxBytes = DefaultMaxBytes;
    private static readonly List<string> RecentErrorList = [];
    public static IReadOnlyList<string> RecentErrors { get { lock (Sync) return RecentErrorList.ToList(); } }
    private static void RememberError(string category, string message)
    {
        lock (Sync)
        {
            RecentErrorList.Add($"{DateTimeOffset.Now:HH:mm:ss} [{category}] {Redact(message)}");
            if (RecentErrorList.Count > 50) RecentErrorList.RemoveAt(0);
        }
    }

    public static string? LogDirectory => _logDirectory;
    public static string? LogFilePath => _logFilePath;

    public static void ClearRecentErrors()
    {
        lock (Sync) RecentErrorList.Clear();
    }

    public static void Initialize(string dataDirectory, int maxBytes = DefaultMaxBytes)
    {
        try
        {
            var dir = Path.Combine(dataDirectory, "logs");
            Directory.CreateDirectory(dir);
            lock (Sync)
            {
                _logDirectory = dir;
                _logFilePath = Path.Combine(dir, "attoy.log");
                _maxBytes = Math.Max(4096, maxBytes);
            }
            Info("log", $"logging initialized ({dir})");
        }
        catch (Exception)
        {
            // File logging is best-effort only.
        }
    }

    public static void Info(string category, string message) => Write("INFO", category, message);
    public static void Warn(string category, string message) => Write("WARN", category, message);
    public static void Error(string category, string message)
    {
        RememberError(category, message);
        Write("ERROR", category, message);
    }

    public static void RecordException(string category, Exception exception, string? context = null)
    {
        var text = (context is null ? string.Empty : context + ": ") + exception.GetType().Name + ": " + exception.Message;
        Error(category, text + Environment.NewLine + exception.StackTrace);
    }

    /// <summary>Write a dedicated crash log file containing the exception details.</summary>
    public static string? WriteCrash(Exception exception, string context = "unhandled")
    {
        try
        {
            var dir = _logDirectory;
            if (dir is null) return null;
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, $"crash-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmssfff}.log");
            var body = new StringBuilder()
                .AppendLine("Attoy crash report")
                .AppendLine("Time(UTC): " + DateTimeOffset.UtcNow.ToString("O"))
                .AppendLine("Context: " + context)
                .AppendLine("Version: " + AppVersion.Value)
                .AppendLine("OS: " + System.Runtime.InteropServices.RuntimeInformation.OSDescription)
                .AppendLine("Runtime: " + Environment.Version)
                .AppendLine()
                .AppendLine(Redact(exception.ToString()))
                .ToString();
            File.WriteAllText(path, body, Encoding.UTF8);
            Error(category: "crash", context + ": " + exception.GetType().Name + ": " + exception.Message);
            return path;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static IReadOnlyList<string> ReadRecent(int maxLines = 200)
    {
        try
        {
            string? path;
            lock (Sync) path = _logFilePath;
            if (path is null || !File.Exists(path)) return [];
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var lines = new Queue<string>(Math.Max(1, maxLines));
            while (reader.ReadLine() is { } line)
            {
                lines.Enqueue(line);
                if (lines.Count > maxLines) lines.Dequeue();
            }
            return lines.ToArray();
        }
        catch (Exception)
        {
            return [];
        }
    }

    /// <summary>Redact common secret shapes from diagnostic text.</summary>
    public static string Redact(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var value = text;
        value = PrivateKeyBlockRegex().Replace(value, "[REDACTED PRIVATE KEY]");
        value = UrlCredentialRegex().Replace(value, "://***@");
        value = AssignmentSecretRegex().Replace(value, "$1=***");
        value = BearerRegex().Replace(value, "Bearer ***");
        return value;
    }

    private static void Write(string level, string category, string message)
    {
        try
        {
            string? path;
            int maxBytes;
            lock (Sync)
            {
                path = _logFilePath;
                maxBytes = _maxBytes;
            }
            if (path is null) return;
            var line = $"{DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm:ss.fff}Z [{level}] [{category}] {Redact(message)}{Environment.NewLine}";
            lock (Sync)
            {
                if (_logFilePath is null) return;
                Directory.CreateDirectory(_logDirectory!);
                RotateIfNeeded(_logFilePath, maxBytes);
                File.AppendAllText(_logFilePath, line, Encoding.UTF8);
            }
        }
        catch (Exception)
        {
            // Never let logging throw into application code.
        }
    }

    private static void RotateIfNeeded(string path, int maxBytes)
    {
        if (!File.Exists(path)) return;
        var info = new FileInfo(path);
        if (info.Length <= maxBytes) return;
        var dir = Path.GetDirectoryName(path)!;
        var stem = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (var i = DefaultMaxFiles; i >= 1; i--)
        {
            var oldPath = Path.Combine(dir, $"{stem}.{i}{ext}");
            var prevPath = i == 1 ? path : Path.Combine(dir, $"{stem}.{i - 1}{ext}");
            if (!File.Exists(prevPath)) continue;
            if (File.Exists(oldPath)) File.Delete(oldPath);
            File.Move(prevPath, oldPath);
        }
    }

    [GeneratedRegex(@"-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----[\s\S]*?-----END [A-Z0-9 ]*PRIVATE KEY-----")]
    private static partial Regex PrivateKeyBlockRegex();

    [GeneratedRegex(@"(?i)([a-z][a-z0-9+.-]*://)[^\s/@:]+:[^\s/@]*@")]
    private static partial Regex UrlCredentialRegex();

    [GeneratedRegex(@"(?i)\b(password|passphrase|secret|token|api[_-]?key|authorization)\b\s*[=:]\s*[^\s,;]+")]
    private static partial Regex AssignmentSecretRegex();

    [GeneratedRegex(@"(?i)\bBearer\s+[A-Za-z0-9._~+/=-]+")]
    private static partial Regex BearerRegex();
}
