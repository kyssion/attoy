using System.Net.Http;
using System.Text.RegularExpressions;
using Attoy.Core.History;
using Attoy.Core.Settings;

namespace Attoy.App.Services;

public sealed class RememberedDirectoryStore
{
    private readonly SettingsService? _settings;
    public const int MaxEntries = 200;
    public RememberedDirectoryStore(SettingsService? settings = null) => _settings = settings;

    public string? Get(string key)
    {
        if (_settings is null || string.IsNullOrWhiteSpace(key)) return null;
        try
        {
            var map = _settings.Get<Dictionary<string, string>>("remembered_directories");
            return map.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value : null;
        }
        catch (Exception) { return null; }
    }

    public bool Set(string key, string? directory)
    {
        if (_settings is null || string.IsNullOrWhiteSpace(key)) return false;
        var clean = (directory ?? string.Empty).Trim();
        if (clean.Length > 4096 || clean.Any(char.IsControl)) return false;
        try
        {
            var map = _settings.Get<Dictionary<string, string>>("remembered_directories");
            if (clean.Length == 0) map.Remove(key);
            else map[key] = clean;
            while (map.Count > MaxEntries)
                map.Remove(map.Keys.First());
            _settings.Set("remembered_directories", map);
            return true;
        }
        catch (Exception) { return false; }
    }
}

public static class ShellPromptIdleValidator
{
    public static bool IsStrictIdlePrompt(string? screenTail, bool commandRunning, string? promptRegex = null)
    {
        if (commandRunning || string.IsNullOrWhiteSpace(screenTail)) return false;
        var lastLine = screenTail.Replace("\r\n", "\n").Replace('\r', '\n')
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? string.Empty;
        if (lastLine.Length == 0) return false;
        if (!string.IsNullOrWhiteSpace(promptRegex))
        {
            try { return Regex.IsMatch(lastLine, promptRegex, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50)); }
            catch (ArgumentException) { return false; }
        }
        return lastLine.EndsWith('$') || lastLine.EndsWith('#') || lastLine.EndsWith('%') || lastLine.EndsWith('>') || lastLine.EndsWith('➜');
    }
}

public static class InlineCompletion
{
    public static string Suffix(string? currentLine, IEnumerable<string>? history, int maxCandidates = 12)
    {
        var line = currentLine ?? string.Empty;
        if (line.Length == 0) return string.Empty;
        var match = (history ?? []).FirstOrDefault(item =>
            item.Length > line.Length && item.StartsWith(line, StringComparison.OrdinalIgnoreCase));
        if (match is not null) return match[line.Length..];
        var candidate = CommandCompletionService.Suggest(line, history, maxCandidates).FirstOrDefault();
        return candidate?.Suffix ?? string.Empty;
    }
}

public sealed record CommandCatalogFetchResult(
    bool Success, IReadOnlyList<string> Commands, IReadOnlyList<string> Attempts, string Error);

/// <summary>Fetches a bounded plain-text command catalog from primary + mirror URLs with explicit failure reporting.</summary>
public sealed class CommandCatalogUpdater
{
    public const int MaxBytes = 512 * 1024;
    public const int MaxCommands = 5000;
    private readonly HttpClient _http;
    public CommandCatalogUpdater(HttpClient? http = null) => _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(15) };

    public async Task<CommandCatalogFetchResult> FetchAsync(IReadOnlyList<string> urls, CancellationToken cancellationToken = default)
    {
        var attempts = new List<string>();
        var errors = new List<string>();
        foreach (var raw in urls.Where(url => !string.IsNullOrWhiteSpace(url)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(raw.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != "https")
            {
                attempts.Add($"{raw}: 仅允许 HTTPS");
                errors.Add("仅允许 HTTPS");
                continue;
            }
            try
            {
                using var response = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                if (!response.IsSuccessStatusCode) { attempts.Add($"{uri}: HTTP {(int)response.StatusCode}"); errors.Add($"HTTP {(int)response.StatusCode}"); continue; }
                if (response.Content.Headers.ContentLength is > MaxBytes) { attempts.Add($"{uri}: 超过大小上限"); errors.Add("超过大小上限"); continue; }
                await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
                using var memory = new MemoryStream();
                var buffer = new byte[8192];
                while (true)
                {
                    var read = await stream.ReadAsync(buffer, cancellationToken);
                    if (read <= 0) break;
                    if (memory.Length + read > MaxBytes) { errors.Add("超过大小上限"); break; }
                    memory.Write(buffer, 0, read);
                }
                if (memory.Length > MaxBytes) { attempts.Add($"{uri}: 超过大小上限"); continue; }
                var commands = System.Text.Encoding.UTF8.GetString(memory.ToArray())
                    .Replace("\r\n", "\n").Replace('\r', '\n').Split('\n')
                    .Select(line => line.Trim()).Where(line => line.Length is > 0 and <= 256 && !line.Any(char.IsControl))
                    .Distinct(StringComparer.Ordinal).OrderBy(line => line, StringComparer.Ordinal).Take(MaxCommands).ToList();
                if (commands.Count == 0) { attempts.Add($"{uri}: 空命令库"); errors.Add("空命令库"); continue; }
                attempts.Add($"{uri}: 成功 ({commands.Count} 条)");
                return new CommandCatalogFetchResult(true, commands, attempts, string.Empty);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
            {
                attempts.Add($"{uri}: {ex.Message}");
                errors.Add(ex.Message);
            }
        }
        return new CommandCatalogFetchResult(false, [], attempts, errors.Count == 0 ? "未配置命令库地址" : string.Join("；", errors.Distinct()));
    }
}
