using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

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
        if (string.IsNullOrWhiteSpace(options.Token)) throw new ArgumentException("仓库 Token 不能为空", nameof(options));
        if (string.IsNullOrWhiteSpace(options.Repository)) throw new ArgumentException("仓库名称不能为空", nameof(options));
        if (options.Repository.IndexOfAny(['\0', '\r', '\n']) >= 0)
            throw new ArgumentException("仓库名称无效", nameof(options));
        if (options.Provider == RepoFileProvider.Gitea && options.Repository.Split('/', StringSplitOptions.RemoveEmptyEntries).Length != 2)
            throw new ArgumentException("Gitea 仓库必须是 owner/name 形式", nameof(options));
        if (options.Provider == RepoFileProvider.GitLab && options.Repository.Split('/', StringSplitOptions.RemoveEmptyEntries).Length < 2)
            throw new ArgumentException("GitLab 仓库必须包含命名空间与项目名", nameof(options));
        if (string.IsNullOrWhiteSpace(options.Branch) || options.Branch.IndexOfAny(['\\', '\0', '\r', '\n']) >= 0 ||
            options.Branch.StartsWith('/') || options.Branch.EndsWith('/') || options.Branch.Contains("..", StringComparison.Ordinal))
            throw new ArgumentException("分支名称无效", nameof(options));
        if (string.IsNullOrWhiteSpace(options.Path) || options.Path.IndexOfAny(['\0', '\r', '\n']) >= 0 || options.Path.Contains("..", StringComparison.Ordinal))
            throw new ArgumentException("仓库文件路径无效", nameof(options));
        _server = options.Server ?? new Uri(options.Provider == RepoFileProvider.GitLab ? "https://gitlab.com" : "https://gitea.com");
        if (!_server.IsAbsoluteUri || _server.Scheme is not ("http" or "https"))
            throw new ArgumentException("仓库服务地址必须是 http(s) 绝对地址", nameof(options));
        if (_server.Scheme == "http" && !options.AllowInsecureHttp)
            throw new ArgumentException("仓库默认要求 HTTPS；如使用局域网 HTTP 请显式允许不安全 HTTP", nameof(options));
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
            throw new SyncBackendException($"仓库认证失败（HTTP {(int)response.StatusCode}）");
        if (!response.IsSuccessStatusCode)
            throw new SyncBackendException($"仓库读取失败（HTTP {(int)response.StatusCode}）");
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
            if (payload.Length > MaxPayloadBytes) throw new SyncBackendException("仓库同步文件超过 64 MiB 上限");
            if (string.IsNullOrEmpty(tag)) tag = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
            return new SyncRemoteState(tag, payload);
        }
        catch (JsonException ex)
        {
            throw new SyncBackendException("仓库响应无法解析", ex);
        }
        catch (FormatException ex)
        {
            throw new SyncBackendException("仓库同步文件不是有效的 Attoy 同步包", ex);
        }
    }

    public async Task<SyncPushResult> PushAsync(SyncRemoteState? expected, byte[] encryptedPayload,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(encryptedPayload);
        if (encryptedPayload.Length > MaxPayloadBytes) return SyncPushResult.Failed("同步载荷超过 64 MiB 上限");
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
                return SyncPushResult.Failed($"仓库认证失败（HTTP {(int)response.StatusCode}）");
            if (!response.IsSuccessStatusCode)
            {
                var message = await SafeReadAsync(response, cancellationToken).ConfigureAwait(false);
                if (message.Contains("sha", StringComparison.OrdinalIgnoreCase) ||
                    message.Contains("changed", StringComparison.OrdinalIgnoreCase) ||
                    message.Contains("already exist", StringComparison.OrdinalIgnoreCase))
                    return SyncPushResult.ConflictResult();
                return SyncPushResult.Failed($"仓库上传失败（HTTP {(int)response.StatusCode}）");
            }
            return SyncPushResult.Ok(null);
        }
        catch (SyncBackendException ex) { return SyncPushResult.Failed(ex.Message); }
        catch (HttpRequestException ex) { return SyncPushResult.Failed("仓库网络错误：" + ex.Message); }
    }

    public async Task<string> TestAsync(CancellationToken cancellationToken = default)
    {
        using var response = await SendAsync(HttpMethod.Get, ContentRoute(includeRef: true), null, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new SyncBackendException($"仓库认证失败（HTTP {(int)response.StatusCode}）");
        if (response.IsSuccessStatusCode) return "仓库连接成功";
        if (response.StatusCode == HttpStatusCode.NotFound) return "仓库连接成功（同步文件尚未创建）";
        throw new SyncBackendException($"仓库连接测试失败（HTTP {(int)response.StatusCode}）");
    }

    private async Task<byte[]> FetchRawAsync(CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Get, RawRoute(), null, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new SyncBackendException($"仓库原始文件读取失败（HTTP {(int)response.StatusCode}）");
        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        if (bytes.Length > MaxPayloadBytes) throw new SyncBackendException("仓库同步文件超过 64 MiB 上限");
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
