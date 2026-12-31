using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Attoy.Core.I18n;

namespace Attoy.Sync;

public enum GistProvider
{
    GitHub,
    Gitee,
}

public sealed record GistSyncOptions
{
    public GistProvider Provider { get; init; } = GistProvider.GitHub;
    public Uri? ApiBase { get; init; }
    public required string GistId { get; init; }
    public string FileName { get; init; } = "attoy-sync.bin";
    public required string Token { get; init; }
    public bool AllowInsecureHttp { get; init; }
}

/// <summary>Encrypted sync file stored in a GitHub Gist or Gitee code snippet.</summary>
public sealed class GistSyncBackend : ISyncConnectableBackend, IDisposable
{
    private const int MaxPayloadBytes = 64 * 1024 * 1024;
    private readonly GistSyncOptions _options;
    private readonly Uri _apiBase;
    private readonly HttpClient _client;
    private readonly bool _ownsClient;

    public GistSyncBackend(GistSyncOptions options, HttpMessageHandler? handler = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.Token)) throw new ArgumentException(Localization.TCurrent("i18n.sync.gist.token_required"), nameof(options));
        if (string.IsNullOrWhiteSpace(options.GistId) || options.GistId.IndexOfAny(['/', '\\', '?', '#', '\0', '\r', '\n']) >= 0)
            throw new ArgumentException(Localization.TCurrent("i18n.sync.gist.id_invalid"), nameof(options));
        if (string.IsNullOrWhiteSpace(options.FileName) || options.FileName.IndexOfAny(['/', '\\', '\0', '\r', '\n']) >= 0)
            throw new ArgumentException(Localization.TCurrent("i18n.sync.gist.filename_invalid"), nameof(options));
        _apiBase = options.ApiBase ?? new Uri(options.Provider == GistProvider.Gitee ? "https://gitee.com/api/v5" : "https://api.github.com");
        if (!_apiBase.IsAbsoluteUri || _apiBase.Scheme is not ("http" or "https"))
            throw new ArgumentException(Localization.TCurrent("i18n.sync.gist.api_url_invalid"), nameof(options));
        if (_apiBase.Scheme == "http" && !options.AllowInsecureHttp)
            throw new ArgumentException(Localization.TCurrent("i18n.sync.gist.https_required"), nameof(options));
        _options = options;
        if (handler is null)
        {
            handler = new HttpClientHandler { AllowAutoRedirect = false };
            _ownsClient = true;
        }
        _client = new HttpClient(handler, disposeHandler: _ownsClient) { Timeout = TimeSpan.FromSeconds(60) };
    }

    public string Id => _options.Provider == GistProvider.Gitee ? "gitee" : "gist";

    public async Task<SyncRemoteState?> FetchAsync(CancellationToken cancellationToken = default)
    {
        using var response = await SendAsync(HttpMethod.Get, $"/gists/{Uri.EscapeDataString(_options.GistId)}", null, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new SyncBackendException(Localization.FormatCurrent("i18n.sync.gist.auth_failed", (int)response.StatusCode));
        if (!response.IsSuccessStatusCode)
            throw new SyncBackendException(Localization.FormatCurrent("i18n.sync.gist.read_failed", (int)response.StatusCode));
        var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        var content = TryReadFileContent(text, _options.FileName);
        if (content is null) return null;
        byte[] payload;
        try
        {
            payload = Convert.FromBase64String(content.Trim());
        }
        catch (FormatException ex)
        {
            throw new SyncBackendException(Localization.TCurrent("i18n.sync.gist.invalid_payload"), ex);
        }
        if (payload.Length > MaxPayloadBytes) throw new SyncBackendException(Localization.TCurrent("i18n.sync.gist.remote_too_large"));
        return new SyncRemoteState(Tag(payload), payload);
    }

    public async Task<SyncPushResult> PushAsync(SyncRemoteState? expected, byte[] encryptedPayload,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(encryptedPayload);
        if (encryptedPayload.Length > MaxPayloadBytes) return SyncPushResult.Failed(Localization.TCurrent("i18n.sync.payload_too_large"));
        try
        {
            var current = await FetchAsync(cancellationToken).ConfigureAwait(false);
            if (!string.Equals(current?.ETag, expected?.ETag, StringComparison.Ordinal))
                return SyncPushResult.ConflictResult();
            var content = Convert.ToBase64String(encryptedPayload);
            var body = JsonSerializer.Serialize(new
            {
                description = "Attoy encrypted sync",
                files = new Dictionary<string, object> { [_options.FileName] = new { content } },
            });
            using var response = await SendAsync(HttpMethod.Patch, $"/gists/{Uri.EscapeDataString(_options.GistId)}",
                new StringContent(body, Encoding.UTF8, "application/json"), cancellationToken,
                allowPatchFallback: true).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.PreconditionFailed or HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity)
                return SyncPushResult.ConflictResult();
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return SyncPushResult.Failed(Localization.FormatCurrent("i18n.sync.gist.auth_failed", (int)response.StatusCode));
            if (!response.IsSuccessStatusCode)
                return SyncPushResult.Failed(Localization.FormatCurrent("i18n.sync.gist.upload_failed", (int)response.StatusCode));
            return SyncPushResult.Ok(Tag(encryptedPayload));
        }
        catch (SyncBackendException ex) { return SyncPushResult.Failed(ex.Message); }
        catch (HttpRequestException ex) { return SyncPushResult.Failed(Localization.FormatCurrent("i18n.sync.gist.network_error", ex.Message)); }
    }

    public async Task<string> TestAsync(CancellationToken cancellationToken = default)
    {
        using var response = await SendAsync(HttpMethod.Get, $"/gists/{Uri.EscapeDataString(_options.GistId)}", null, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new SyncBackendException(Localization.FormatCurrent("i18n.sync.gist.auth_failed", (int)response.StatusCode));
        if (response.IsSuccessStatusCode) return Localization.TCurrent("i18n.sync.gist.connect_success");
        if (response.StatusCode == HttpStatusCode.NotFound) throw new SyncBackendException(Localization.TCurrent("i18n.sync.gist.not_found"));
        throw new SyncBackendException(Localization.FormatCurrent("i18n.sync.gist.test_failed", (int)response.StatusCode));
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string route, HttpContent? content,
        CancellationToken cancellationToken, bool allowPatchFallback = false)
    {
        var target = new Uri(_apiBase.AbsoluteUri.TrimEnd('/') + route);
        if (_options.Provider == GistProvider.Gitee)
        {
            var builder = new UriBuilder(target);
            var query = builder.Query.TrimStart('?');
            builder.Query = (string.IsNullOrEmpty(query) ? string.Empty : query + "&") + "access_token=" + Uri.EscapeDataString(_options.Token);
            target = builder.Uri;
        }
        using var request = new HttpRequestMessage(method, target) { Content = content };
        request.Headers.TryAddWithoutValidation("User-Agent", "Attoy");
        if (_options.Provider == GistProvider.GitHub)
        {
            request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + _options.Token);
            request.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");
            request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
        }
        else
        {
            request.Headers.TryAddWithoutValidation("Accept", "application/json");
        }
        var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (allowPatchFallback && response.StatusCode == HttpStatusCode.MethodNotAllowed)
        {
            // Some Gitee/GitHub-compatible endpoints only accept PUT for gist updates.
            response.Dispose();
            using var put = new HttpRequestMessage(HttpMethod.Put, target) { Content = content };
            foreach (var header in request.Headers)
                put.Headers.TryAddWithoutValidation(header.Key, header.Value);
            response = await _client.SendAsync(put, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        }
        return response;
    }

    private static string? TryReadFileContent(string json, string fileName)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("files", out var files)) return null;
            JsonElement map;
            if (files.ValueKind == JsonValueKind.String)
            {
                var raw = files.GetString();
                if (string.IsNullOrWhiteSpace(raw)) return null;
                using var inner = JsonDocument.Parse(raw);
                map = inner.RootElement.Clone();
            }
            else
            {
                map = files;
            }
            if (map.ValueKind != JsonValueKind.Object || !map.TryGetProperty(fileName, out var file)) return null;
            return file.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String
                ? content.GetString()
                : null;
        }
        catch (JsonException ex)
        {
            throw new SyncBackendException(Localization.TCurrent("i18n.sync.gist.response_invalid"), ex);
        }
    }

    private static string Tag(byte[] payload) => Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();

    public void Dispose()
    {
        if (_ownsClient) _client.Dispose();
    }
}
