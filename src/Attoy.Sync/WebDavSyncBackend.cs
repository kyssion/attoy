using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace Attoy.Sync;

public sealed record WebDavSyncOptions
{
    public required Uri BaseUri { get; init; }
    public string RemotePath { get; init; } = "attoy-sync.bin";
    public string? Username { get; init; }
    public string? Password { get; init; }
    public bool AllowInsecureHttp { get; init; }
    public int MaxRedirects { get; init; } = 5;
}

/// <summary>
/// WebDAV sync backend using conditional PUT (ETag / If-Match / If-None-Match).
/// Redirects are followed manually: HTTPS downgrade is always rejected, cross-host
/// redirects are rejected for uploads and strip credentials for downloads.
/// </summary>
public sealed class WebDavSyncBackend : ISyncConnectableBackend, IDisposable
{
    private const int MaxPayloadBytes = 64 * 1024 * 1024;
    private readonly HttpClient _client;
    private readonly bool _ownsClient;
    private readonly Uri _baseUri;
    private readonly Uri _targetUri;
    private readonly string? _basicAuth;
    private readonly bool _allowInsecureHttp;
    private readonly int _maxRedirects;

    public WebDavSyncBackend(WebDavSyncOptions options, HttpMessageHandler? handler = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.BaseUri is null || !options.BaseUri.IsAbsoluteUri ||
            options.BaseUri.Scheme is not ("http" or "https"))
            throw new ArgumentException("WebDAV 地址必须是 http(s) 绝对地址", nameof(options));
        if (options.BaseUri.Scheme == "http" && !options.AllowInsecureHttp)
            throw new ArgumentException("WebDAV 默认要求 HTTPS；如使用局域网 HTTP 请显式允许不安全 HTTP", nameof(options));
        if (string.IsNullOrWhiteSpace(options.RemotePath) || options.RemotePath.Contains("..", StringComparison.Ordinal))
            throw new ArgumentException("WebDAV 远程路径无效", nameof(options));
        _baseUri = EnsureTrailingSlash(options.BaseUri);
        _targetUri = new Uri(_baseUri, options.RemotePath.TrimStart('/'));
        _allowInsecureHttp = options.AllowInsecureHttp;
        _maxRedirects = Math.Clamp(options.MaxRedirects, 0, 10);
        if (!string.IsNullOrEmpty(options.Username))
        {
            var token = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{options.Username}:{options.Password ?? string.Empty}"));
            _basicAuth = "Basic " + token;
        }
        if (handler is null)
        {
            handler = new HttpClientHandler { AllowAutoRedirect = false };
            _ownsClient = true;
        }
        _client = new HttpClient(handler, disposeHandler: _ownsClient) { Timeout = TimeSpan.FromSeconds(60) };
    }

    public string Id => "webdav";
    public Uri TargetUri => _targetUri;

    public async Task<SyncRemoteState?> FetchAsync(CancellationToken cancellationToken = default)
    {
        using var response = await SendAsync(HttpMethod.Get, null, null, allowCrossHost: true, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new SyncBackendException($"WebDAV 认证失败（HTTP {(int)response.StatusCode}）");
        if (!response.IsSuccessStatusCode)
            throw new SyncBackendException($"WebDAV 读取失败（HTTP {(int)response.StatusCode}）");
        if (response.Content.Headers.ContentLength is > MaxPayloadBytes)
            throw new SyncBackendException("WebDAV 远端同步文件超过 64 MiB 上限");
        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        if (bytes.Length > MaxPayloadBytes) throw new SyncBackendException("WebDAV 远端同步文件超过 64 MiB 上限");
        var etag = response.Headers.ETag?.ToString();
        return new SyncRemoteState(etag, bytes);
    }

    public async Task<SyncPushResult> PushAsync(SyncRemoteState? expected, byte[] encryptedPayload,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(encryptedPayload);
        if (encryptedPayload.Length > MaxPayloadBytes) return SyncPushResult.Failed("同步载荷超过 64 MiB 上限");
        try
        {
            using var response = await SendAsync(HttpMethod.Put, encryptedPayload, request =>
            {
                request.Content!.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                if (!string.IsNullOrEmpty(expected?.ETag))
                    request.Headers.TryAddWithoutValidation("If-Match", expected.ETag);
                else
                    request.Headers.TryAddWithoutValidation("If-None-Match", "*");
            }, allowCrossHost: false, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.PreconditionFailed or HttpStatusCode.Conflict)
                return SyncPushResult.ConflictResult();
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return SyncPushResult.Failed($"WebDAV 认证失败（HTTP {(int)response.StatusCode}）");
            if (!response.IsSuccessStatusCode)
                return SyncPushResult.Failed($"WebDAV 上传失败（HTTP {(int)response.StatusCode}）");
            return SyncPushResult.Ok(response.Headers.ETag?.ToString());
        }
        catch (SyncBackendException ex)
        {
            return SyncPushResult.Failed(ex.Message);
        }
        catch (HttpRequestException ex)
        {
            return SyncPushResult.Failed("WebDAV 网络错误：" + ex.Message);
        }
    }

    public async Task<string> TestAsync(CancellationToken cancellationToken = default)
    {
        using var response = await SendAsync(HttpMethod.Options, null, null, allowCrossHost: false, cancellationToken).ConfigureAwait(false);
        if (response.IsSuccessStatusCode) return $"WebDAV 连接成功（HTTP {(int)response.StatusCode}）";
        throw new SyncBackendException($"WebDAV 连接测试失败（HTTP {(int)response.StatusCode}）");
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, byte[]? body,
        Action<HttpRequestMessage>? configure, bool allowCrossHost, CancellationToken cancellationToken)
    {
        var current = _targetUri;
        for (var redirect = 0; redirect <= _maxRedirects; redirect++)
        {
            using var request = new HttpRequestMessage(method, current);
            if (body is not null) request.Content = new ByteArrayContent(body);
            configure?.Invoke(request);
            if (_basicAuth is not null && SameHost(current, _targetUri))
                request.Headers.Authorization = AuthenticationHeaderValue.Parse(_basicAuth);
            var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (!IsRedirect(response.StatusCode)) return response;
            if (redirect == _maxRedirects)
            {
                response.Dispose();
                throw new SyncBackendException("WebDAV 重定向次数过多");
            }
            var location = response.Headers.Location;
            response.Dispose();
            if (location is null) throw new SyncBackendException("WebDAV 重定向缺少 Location");
            var next = location.IsAbsoluteUri ? location : new Uri(current, location);
            if (current.Scheme == "https" && next.Scheme == "http")
                throw new SyncBackendException("拒绝从 HTTPS 降级到 HTTP");
            if (next.Scheme is not ("http" or "https"))
                throw new SyncBackendException("WebDAV 重定向协议无效");
            if (!allowCrossHost && !SameHost(next, _targetUri))
                throw new SyncBackendException("拒绝跨主机重定向");
            current = next;
        }
        throw new SyncBackendException("WebDAV 重定向次数过多");
    }

    private static bool IsRedirect(HttpStatusCode status) =>
        status is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;

    private static bool SameHost(Uri a, Uri b) =>
        string.Equals(a.Scheme, b.Scheme, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(a.Host, b.Host, StringComparison.OrdinalIgnoreCase) &&
        a.Port == b.Port;

    private static Uri EnsureTrailingSlash(Uri uri) =>
        uri.AbsoluteUri.EndsWith('/') ? uri : new Uri(uri.AbsoluteUri + "/");

    public void Dispose()
    {
        if (_ownsClient) _client.Dispose();
    }
}
