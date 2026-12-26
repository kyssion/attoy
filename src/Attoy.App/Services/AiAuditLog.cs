using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Attoy.Ai;
using Attoy.Core.Json;

namespace Attoy.App.Services;

public sealed record AiAuditEntry(
    DateTimeOffset Timestamp,
    string Tool,
    AiRiskLevel Risk,
    bool Approved,
    bool Executed,
    string HostLabel,
    string ArgumentsDigest,
    string ArgumentsPreview,
    string ResultPreview);

/// <summary>
/// Local bounded JSONL audit for AI tool calls. Arguments are stored as a SHA-256
/// digest plus a redacted preview; the audit file never participates in sync/backup.
/// </summary>
public sealed class AiAuditLog
{
    public const int DefaultMaxEntries = 2000;
    public static readonly TimeSpan DefaultRetention = TimeSpan.FromDays(30);
    private static readonly Regex QuotedSecret = new(
        "(?i)(\"?(?:password|passwd|pwd|token|secret|passphrase|api[_-]?key)\"?'?\\s*[:=]\\s*)\"[^\"]*\"",
        RegexOptions.Compiled);
    private static readonly Regex BareSecret = new(
        "(?i)((?:(?:password|passwd|pwd|token|secret|passphrase|api[_-]?key)\\s*[:=]\\s*))[^\\s\"',}]+",
        RegexOptions.Compiled);
    private static readonly Regex BearerToken = new("(?i)(Bearer\\s+)[A-Za-z0-9._~+/=-]+", RegexOptions.Compiled);

    private readonly string _path;
    private readonly int _maxEntries;
    private readonly TimeSpan _retention;
    private readonly Func<DateTimeOffset> _now;
    private readonly object _sync = new();

    public AiAuditLog(string path, int maxEntries = DefaultMaxEntries, TimeSpan? retention = null, Func<DateTimeOffset>? now = null)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("audit path is required", nameof(path));
        _path = path;
        _maxEntries = Math.Max(1, maxEntries);
        _retention = retention ?? DefaultRetention;
        if (_retention <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(retention), "retention must be positive");
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    public string FilePath => _path;

    public void Append(
        string tool,
        AiRiskLevel risk,
        bool approved,
        bool executed,
        string hostLabel,
        string argumentsJson,
        string resultText)
    {
        var args = string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson;
        var entry = new AiAuditEntry(
            _now(),
            tool ?? string.Empty,
            risk,
            approved,
            executed,
            SanitizeSingleLine(hostLabel, 120),
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(args))).ToLowerInvariant(),
            RedactArguments(args),
            RedactSecrets(SanitizeSingleLine(resultText, 240)));
        var line = JsonSerializer.Serialize(entry, AttoyJson.Options);
        lock (_sync)
        {
            var dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.AppendAllText(_path, line + "\n", Encoding.UTF8);
            TrimLocked();
        }
    }

    public IReadOnlyList<AiAuditEntry> ReadTail(int max = 100)
    {
        max = Math.Clamp(max, 1, 1000);
        lock (_sync)
        {
            if (!File.Exists(_path)) return [];
            var result = new List<AiAuditEntry>();
            try
            {
                foreach (var line in File.ReadLines(_path))
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    try
                    {
                        var entry = JsonSerializer.Deserialize<AiAuditEntry>(line, AttoyJson.Options);
                        if (entry is not null) result.Add(entry);
                    }
                    catch (JsonException) { }
                }
            }
            catch (IOException) { return []; }
            return result.TakeLast(max).ToList();
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            try { if (File.Exists(_path)) File.Delete(_path); } catch (IOException) { }
        }
    }

    /// <summary>Drops entries older than the retention window and beyond maxEntries; returns removed count.</summary>
    public int Prune(DateTimeOffset? now = null)
    {
        lock (_sync)
        {
            if (!File.Exists(_path)) return 0;
            var cutoff = (now ?? _now()) - _retention;
            try
            {
                var lines = File.ReadAllLines(_path);
                var kept = new List<string>();
                var removed = 0;
                foreach (var line in lines)
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    try
                    {
                        var entry = JsonSerializer.Deserialize<AiAuditEntry>(line, AttoyJson.Options);
                        if (entry is null || entry.Timestamp < cutoff) { removed++; continue; }
                        kept.Add(line);
                    }
                    catch (JsonException)
                    {
                        removed++;
                    }
                }
                if (kept.Count > _maxEntries)
                {
                    removed += kept.Count - _maxEntries;
                    kept = kept[^_maxEntries..];
                }
                if (removed > 0)
                    File.WriteAllLines(_path, kept, new UTF8Encoding(false));
                return removed;
            }
            catch (IOException) { return 0; }
        }
    }

    public void ExportToFile(string destination)
    {
        if (string.IsNullOrWhiteSpace(destination)) throw new ArgumentException("destination path is required", nameof(destination));
        lock (_sync)
        {
            var full = Path.GetFullPath(destination);
            var dir = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            if (File.Exists(_path))
                File.WriteAllBytes(full, File.ReadAllBytes(_path));
            else
                File.WriteAllBytes(full, []);
        }
    }

    private void TrimLocked()
    {
        try
        {
            if (!File.Exists(_path)) return;
            var cutoff = _now() - _retention;
            var lines = File.ReadAllLines(_path);
            var kept = new List<string>(lines.Length);
            foreach (var line in lines)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    var entry = JsonSerializer.Deserialize<AiAuditEntry>(line, AttoyJson.Options);
                    if (entry is not null && entry.Timestamp >= cutoff) kept.Add(line);
                }
                catch (JsonException) { }
            }
            if (kept.Count > _maxEntries) kept = kept[^_maxEntries..];
            if (kept.Count != lines.Length)
                File.WriteAllLines(_path, kept, new UTF8Encoding(false));
        }
        catch (IOException) { }
    }

    public static string RedactArguments(string argumentsJson)
    {
        var text = SanitizeSingleLine(argumentsJson, 400);
        text = QuotedSecret.Replace(text, "$1\"***\"");
        text = BareSecret.Replace(text, "$1***");
        return RedactSecrets(text);
    }

    private static string RedactSecrets(string text)
    {
        text = BearerToken.Replace(text, "$1***");
        text = BareSecret.Replace(text, "$1***");
        return text;
    }

    private static string SanitizeSingleLine(string? text, int max)
    {
        var single = (text ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
        single = new string(single.Where(ch => !char.IsControl(ch)).ToArray());
        return single.Length <= max ? single : single[..max] + "…";
    }
}
