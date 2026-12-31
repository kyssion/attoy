using System.Net.Http.Headers;
using System.Text.Json;

namespace Attoy.App.Services;

public static class AppVersion
{
    public const string Value = "0.1.0-dev";
}

public sealed record UpdateInfo(
    string Version,
    string Tag,
    string ReleaseUrl,
    string? Notes,
    string? DownloadUrl);

public sealed record UpdateCheckResult(bool HasUpdate, UpdateInfo? Latest, string Message);

/// <summary>
/// Checks GitHub Releases for newer builds. Works without authentication; release
/// credentials are only needed when publishing assets in CI.
/// </summary>
public sealed class UpdateService
{
    public const string Repository = "kyssion/attoy";
    private readonly HttpClient _http;
    private readonly string _currentVersion;

    public UpdateService(HttpClient? http = null, string? currentVersion = null)
    {
        _http = http ?? CreateDefaultClient();
        _currentVersion = currentVersion ?? AppVersion.Value;
    }

    private static HttpClient CreateDefaultClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Attoy", "0.1"));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    public async Task<UpdateCheckResult> CheckAsync(string channel, CancellationToken cancellationToken = default)
    {
        try
        {
            var url = channel == "beta"
                ? $"https://api.github.com/repos/{Repository}/releases?per_page=10"
                : $"https://api.github.com/repos/{Repository}/releases/latest";
            using var response = await _http.GetAsync(url, cancellationToken);
            if (!response.IsSuccessStatusCode)
                return new UpdateCheckResult(false, null, Localization.FormatCurrent("i18n.service.update.check_failed_http", (int)response.StatusCode));
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            using var document = JsonDocument.Parse(body);
            JsonElement release;
            if (document.RootElement.ValueKind == JsonValueKind.Array)
            {
                release = default;
                var found = false;
                foreach (var item in document.RootElement.EnumerateArray())
                {
                    if (item.TryGetProperty("draft", out var draft) && draft.GetBoolean()) continue;
                    release = item;
                    found = true;
                    break;
                }
                if (!found) return new UpdateCheckResult(false, null, Localization.TCurrent("i18n.service.update.no_release"));
            }
            else
            {
                release = document.RootElement;
            }
            var tag = GetString(release, "tag_name") ?? string.Empty;
            var version = tag.TrimStart('v', 'V');
            var releaseUrl = GetString(release, "html_url") ?? string.Empty;
            var notes = GetString(release, "body");
            string? download = null;
            if (release.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    var urlValue = GetString(asset, "browser_download_url");
                    if (!string.IsNullOrWhiteSpace(urlValue))
                    {
                        download = urlValue;
                        if (urlValue.EndsWith(".dmg", StringComparison.OrdinalIgnoreCase) ||
                            urlValue.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ||
                            urlValue.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase) ||
                            urlValue.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                            break;
                    }
                }
            }
            var info = new UpdateInfo(version, tag, releaseUrl, notes, download);
            if (IsNewer(version, _currentVersion))
                return new UpdateCheckResult(true, info, Localization.FormatCurrent("i18n.service.update.new_version", tag, _currentVersion));
            return new UpdateCheckResult(false, info, Localization.TCurrent("i18n.service.update.up_to_date"));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        {
            return new UpdateCheckResult(false, null, Localization.FormatCurrent("i18n.service.update.check_failed", ex.Message));
        }
    }

    private static string? GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    public static bool IsNewer(string candidate, string current)
    {
        var left = Parse(candidate);
        var right = Parse(current);
        if (left is null) return false;
        if (right is null) return true;
        for (var i = 0; i < Math.Max(left.Length, right.Length); i++)
        {
            var a = i < left.Length ? left[i] : 0;
            var b = i < right.Length ? right[i] : 0;
            if (a > b) return true;
            if (a < b) return false;
        }
        return false;
    }

    private static int[]? Parse(string version)
    {
        var core = version.TrimStart('v', 'V').Split('-', '+')[0];
        var parts = core.Split('.');
        if (parts.Length == 0) return null;
        var numbers = new int[parts.Length];
        for (var i = 0; i < parts.Length; i++)
            if (!int.TryParse(parts[i], out numbers[i])) return null;
        return numbers;
    }
}
