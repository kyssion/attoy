using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Attoy.Core.I18n;

namespace Attoy.Sync;

public enum RepoFileProvider
{
    Gitea,
    GitLab,
}

public sealed record RepoFileSyncOptions
{
    public RepoFileProvider Provider { get; init; } = RepoFileProvider.Gitea;
    public Uri? Server { get; init; }
    public required string Repository { get; init; }
    public string Branch { get; init; } = "main";
    public string Path { get; init; } = "attoy/sync.bin";
    public required string Token { get; init; }
    public bool AllowInsecureHttp { get; init; }
}

/// <summary>
/// One encrypted sync file in a Gitea/Forgejo or GitLab repository via the contents
/// REST API. Gitea uses /api/v1/repos/{owner}/{repo}/contents/{path}; GitLab uses
/// /api/v4/projects/{project}/repository/files/{path}. Every upload is a commit.
/// </summary>
public sealed class RepoFileSyncBackend : ISyncConnectableBackend, IDisposable
{
    private const int MaxPayloadBytes = 64 * 1024 * 1024;
    private readonly RepoFileSyncOptions _options;
    private readonly Uri _server;
    private readonly HttpClient _client;
    private readonly bool _ownsClient;

    public RepoFileSyncBackend(RepoFileSyncOptions options, HttpMessageHandler? handler = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.Token)) throw new ArgumentException(Localization.TCurrent("i18n.sync.repo.token_required"), nameof(options));
        if (string.IsNullOrWhiteSpace(options.Repository)) throw new ArgumentException(Localization.TCurrent("i18n.sync.repo.name_required"), nameof(options));
        if (options.Repository.IndexOfAny(['\0', '\r', '\n']) >= 0)
            throw new ArgumentException(Localization.TCurrent("i18n.sync.repo.name_invalid"), nameof(options));
        if (options.Provider == RepoFileProvider.Gitea && options.Repository.Split('/', StringSplitOptions.RemoveEmptyEntries).Length != 2)
            throw new ArgumentException(Localization.TCurrent("i18n.sync.repo.gitea_format"), nameof(options));
        if (options.Provider == RepoFileProvider.GitLab && options.Repository.Split('/', StringSplitOptions.RemoveEmptyEntries).Length < 2)
            throw new ArgumentException(Localization.TCurrent("i18n.sync.repo.gitlab_format"), nameof(options));
        if (string.IsNullOrWhiteSpace(options.Branch) || options.Branch.IndexOfAny(['\\', '\0', '\r', '\n']) >= 0 ||
            options.Branch.StartsWith('/') || options.Branch.EndsWith('/') || options.Branch.Contains("..", StringComparison.Ordinal))
            throw new ArgumentException(Localization.TCurrent("i18n.sync.repo.branch_invalid"), nameof(options));
        if (string.IsNullOrWhiteSpace(options.Path) || options.Path.IndexOfAny(['\0', '\r', '\n']) >= 0 || options.Path.Contains("..", StringComparison.Ordinal))
            throw new ArgumentException(Localization.TCurrent("i18n.sync.repo.path_invalid"), nameof(options));
        _server = options.Server ?? new Uri(options.Provider == RepoFileProvider.GitLab ? "https://gitlab.com" : "https://gitea.com");
        if (!_server.IsAbsoluteUri || _server.Scheme is not ("http" or "https"))
            throw new ArgumentException(Localization.TCurrent("i18n.sync.repo.server_invalid"), nameof(options));
        if (_server.Scheme == "http" && !options.AllowInsecureHttp)
            throw new ArgumentException(Localization.TCurrent("i18n.sync.repo.https_required"), nameof(options));
        _options = options with
        {
            Repository = options.Repository.Trim().Trim('/'),
            Branch = options.Branch.Trim(),
            Path = options.Path.Trim().Trim('/'),
        };
        if (handler is null)
        {
            handler = new HttpClientHandler { AllowAutoRedirect = false };
            _ownsClient = true;
        }
        _client = new HttpClient(handler, disposeHandler: _ownsClient) { Timeout = TimeSpan.FromSeconds(60) };
    }

    public string Id => _options.Provider == RepoFileProvider.GitLab ? "gitlab" : "gitea";

    public async Task<SyncRemoteState?> FetchAsync(CancellationToken cancellationToken = default)
    {
        using var response = await SendAsync(HttpMethod.Get, ContentRoute(includeRef: true), null, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new SyncBackendException(Localization.FormatCurrent("i18n.sync.repo.auth_failed", (int)response.StatusCode));
        if (!response.IsSuccessStatusCode)
            throw new SyncBackendException(Localization.FormatCurrent("i18n.sync.repo.read_failed", (int)response.StatusCode));
        var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;
            var tag = _options.Provider == RepoFileProvider.GitLab
                ? GetString(root, "last_commit_id") ?? GetString(root, "blob_id") ?? GetString(root, "sha") ?? string.Empty
                : GetString(root, "sha") ?? string.Empty;
            var content = GetString(root, "content") ?? string.Empty;
            var size = root.TryGetProperty("size", out var sizeElement) && sizeElement.TryGetInt64(out var number) ? number : 0;
            byte[] payload;
            if (string.IsNullOrEmpty(content) && size > 0)
                payload = await FetchRawAsync(cancellationToken).ConfigureAwait(false);
            else
                payload = Convert.FromBase64String(content.Trim());
            if (payload.Length > MaxPayloadBytes) throw new SyncBackendException(Localization.TCurrent("i18n.sync.repo.remote_too_large"));
            if (string.IsNullOrEmpty(tag)) tag = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
            return new SyncRemoteState(tag, payload);
        }
        catch (JsonException ex)
        {
            throw new SyncBackendException(Localization.TCurrent("i18n.sync.repo.response_invalid"), ex);
        }
        catch (FormatException ex)
        {
            throw new SyncBackendException(Localization.TCurrent("i18n.sync.repo.invalid_payload"), ex);
        }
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
            var body = new Dictionary<string, object>
            {
                ["branch"] = _options.Branch,
                ["content"] = content,
                ["commit_message"] = "Attoy encrypted sync",
            };
            if (_options.Provider == RepoFileProvider.GitLab) body["encoding"] = "base64";
            var method = current is null ? HttpMethod.Post : HttpMethod.Put;
            if (current is not null)
            {
                if (_options.Provider == RepoFileProvider.GitLab) body["last_commit_id"] = current.ETag ?? string.Empty;
                else body["sha"] = current.ETag ?? string.Empty;
            }
            var json = JsonSerializer.Serialize(body);
            using var response = await SendAsync(method, ContentRoute(includeRef: false),
                new StringContent(json, Encoding.UTF8, "application/json"), cancellationToken).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.PreconditionFailed or HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity)
                return SyncPushResult.ConflictResult();
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return SyncPushResult.Failed(Localization.FormatCurrent("i18n.sync.repo.auth_failed", (int)response.StatusCode));
            if (!response.IsSuccessStatusCode)
            {
                var message = await SafeReadAsync(response, cancellationToken).ConfigureAwait(false);
                if (message.Contains("sha", StringComparison.OrdinalIgnoreCase) ||
                    message.Contains("changed", StringComparison.OrdinalIgnoreCase) ||
                    message.Contains("already exist", StringComparison.OrdinalIgnoreCase))
                    return SyncPushResult.ConflictResult();
                return SyncPushResult.Failed(Localization.FormatCurrent("i18n.sync.repo.upload_failed", (int)response.StatusCode));
            }
            return SyncPushResult.Ok(null);
        }
        catch (SyncBackendException ex) { return SyncPushResult.Failed(ex.Message); }
        catch (HttpRequestException ex) { return SyncPushResult.Failed(Localization.FormatCurrent("i18n.sync.repo.network_error", ex.Message)); }
    }

    public async Task<string> TestAsync(CancellationToken cancellationToken = default)
    {
        using var response = await SendAsync(HttpMethod.Get, ContentRoute(includeRef: true), null, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new SyncBackendException(Localization.FormatCurrent("i18n.sync.repo.auth_failed", (int)response.StatusCode));
        if (response.IsSuccessStatusCode) return Localization.TCurrent("i18n.sync.repo.connect_success");
        if (response.StatusCode == HttpStatusCode.NotFound) return Localization.TCurrent("i18n.sync.repo.connect_success_no_file");
        throw new SyncBackendException(Localization.FormatCurrent("i18n.sync.repo.test_failed", (int)response.StatusCode));
    }

    private async Task<byte[]> FetchRawAsync(CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Get, RawRoute(), null, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new SyncBackendException(Localization.FormatCurrent("i18n.sync.repo.raw_read_failed", (int)response.StatusCode));
        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        if (bytes.Length > MaxPayloadBytes) throw new SyncBackendException(Localization.TCurrent("i18n.sync.repo.remote_too_large"));
        return bytes;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string route, HttpContent? content,
        CancellationToken cancellationToken)
    {
        var target = new Uri(_server.AbsoluteUri.TrimEnd('/') + route);
        using var request = new HttpRequestMessage(method, target) { Content = content };
        request.Headers.TryAddWithoutValidation("User-Agent", "Attoy");
        request.Headers.TryAddWithoutValidation("Accept", "application/json");
        if (_options.Provider == RepoFileProvider.GitLab)
            request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + _options.Token);
        else
            request.Headers.TryAddWithoutValidation("Authorization", "token " + _options.Token);
        return await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
    }

    private string ContentRoute(bool includeRef)
    {
        var escapedPath = string.Join('/', _options.Path.Split('/').Select(Uri.EscapeDataString));
        var route = _options.Provider == RepoFileProvider.GitLab
            ? $"/api/v4/projects/{Uri.EscapeDataString(_options.Repository)}/repository/files/{Uri.EscapeDataString(_options.Path)}"
            : $"/api/v1/repos/{string.Join('/', _options.Repository.Split('/').Select(Uri.EscapeDataString))}/contents/{escapedPath}";
        return includeRef ? route + "?ref=" + Uri.EscapeDataString(_options.Branch) : route;
    }

    private string RawRoute()
    {
        var escapedPath = string.Join('/', _options.Path.Split('/').Select(Uri.EscapeDataString));
        return _options.Provider == RepoFileProvider.GitLab
            ? $"/api/v4/projects/{Uri.EscapeDataString(_options.Repository)}/repository/files/{Uri.EscapeDataString(_options.Path)}/raw?ref={Uri.EscapeDataString(_options.Branch)}"
            : $"/api/v1/repos/{string.Join('/', _options.Repository.Split('/').Select(Uri.EscapeDataString))}/raw/{escapedPath}?ref={Uri.EscapeDataString(_options.Branch)}";
    }

    private static string? GetString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static async Task<string> SafeReadAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try { return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false); }
        catch (Exception) { return string.Empty; }
    }

    public void Dispose()
    {
        if (_ownsClient) _client.Dispose();
    }
}
