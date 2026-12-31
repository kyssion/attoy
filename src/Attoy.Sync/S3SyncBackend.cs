using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Attoy.Core.I18n;

namespace Attoy.Sync;

public sealed record S3SyncOptions
{
    public required Uri Endpoint { get; init; }
    public string Region { get; init; } = "us-east-1";
    public required string Bucket { get; init; }
    public string Key { get; init; } = "attoy/backup.attoybak";
    public required string AccessKey { get; init; }
    public required string SecretKey { get; init; }
    public bool PathStyle { get; init; }
    public bool AllowInsecureHttp { get; init; }
}

/// <summary>AWS Signature Version 4 signer for a single S3 object request (no presigned URLs).</summary>
public static class S3Signer
{
    public const string Algorithm = "AWS4-HMAC-SHA256";
    private const string DateLayout = "yyyyMMdd'T'HHmmss'Z'";

    public static void Sign(HttpRequestMessage request, string payloadHash, string accessKey, string secretKey,
        string region, DateTimeOffset now, string service = "s3")
    {
        ArgumentNullException.ThrowIfNull(request);
        var uri = request.RequestUri ?? throw new ArgumentException("request URI is required", nameof(request));
        now = now.ToUniversalTime();
        var stamp = now.ToString(DateLayout, CultureInfo.InvariantCulture);
        request.Headers.TryAddWithoutValidation("X-Amz-Date", stamp);
        var headers = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["host"] = uri.Authority,
        };
        foreach (var header in request.Headers)
        {
            var name = header.Key.ToLowerInvariant();
            if (name is "authorization" or "user-agent" or "content-length") continue;
            headers[name] = NormalizeHeaderValues(header.Value);
        }
        if (request.Content is not null)
        {
            foreach (var header in request.Content.Headers)
            {
                var name = header.Key.ToLowerInvariant();
                if (name is "authorization" or "user-agent" or "content-length") continue;
                headers[name] = NormalizeHeaderValues(header.Value);
            }
        }
        var signedHeaders = string.Join(';', headers.Keys);
        var canonicalHeaders = new StringBuilder();
        foreach (var (name, value) in headers)
            canonicalHeaders.Append(name).Append(':').Append(value).Append('\n');
        var canonicalRequest = string.Join('\n',
            request.Method.Method,
            CanonicalUri(uri),
            CanonicalQuery(uri),
            canonicalHeaders.ToString(),
            signedHeaders,
            payloadHash);
        var scope = $"{stamp[..8]}/{region}/{service}/aws4_request";
        var digest = Hex(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalRequest)));
        var stringToSign = $"{Algorithm}\n{stamp}\n{scope}\n{digest}";
        var key = HmacSha256(Encoding.UTF8.GetBytes("AWS4" + secretKey), stamp[..8]);
        key = HmacSha256(key, region);
        key = HmacSha256(key, service);
        key = HmacSha256(key, "aws4_request");
        var signature = Hex(HmacSha256(key, stringToSign));
        request.Headers.TryAddWithoutValidation("Authorization",
            $"{Algorithm} Credential={accessKey}/{scope}, SignedHeaders={signedHeaders}, Signature={signature}");
    }

    public static string EmptyPayloadHash { get; } = Hex(SHA256.HashData([]));

    public static string PayloadHash(byte[]? body) => body is null ? EmptyPayloadHash : Hex(SHA256.HashData(body));

    private static string NormalizeHeaderValues(IEnumerable<string> values) =>
        string.Join(',', values.Select(value => string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))));

    private static string CanonicalUri(Uri uri)
    {
        var path = uri.GetComponents(UriComponents.Path, UriFormat.UriEscaped);
        return string.IsNullOrEmpty(path) ? "/" : "/" + path;
    }

    private static string CanonicalQuery(Uri uri)
    {
        if (string.IsNullOrEmpty(uri.Query)) return string.Empty;
        var pairs = new List<string>();
        foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=', 2);
            var name = Uri.UnescapeDataString(parts[0].Replace('+', ' '));
            var value = parts.Length > 1 ? Uri.UnescapeDataString(parts[1].Replace('+', ' ')) : string.Empty;
            pairs.Add(AwsEscape(name) + "=" + AwsEscape(value));
        }
        pairs.Sort(StringComparer.Ordinal);
        return string.Join('&', pairs);
    }

    private static string AwsEscape(string text)
    {
        const string digits = "0123456789ABCDEF";
        var builder = new StringBuilder();
        foreach (var b in Encoding.UTF8.GetBytes(text))
        {
            if (b is >= (byte)'A' and <= (byte)'Z' or >= (byte)'a' and <= (byte)'z' or >= (byte)'0' and <= (byte)'9' ||
                b is (byte)'-' or (byte)'_' or (byte)'.' or (byte)'~')
            {
                builder.Append((char)b);
            }
            else
            {
                builder.Append('%').Append(digits[b >> 4]).Append(digits[b & 0x0F]);
            }
        }
        return builder.ToString();
    }

    private static byte[] HmacSha256(byte[] key, string data)
    {
        using var hmac = new HMACSHA256(key);
        return hmac.ComputeHash(Encoding.UTF8.GetBytes(data));
    }

    private static string Hex(byte[] bytes) => Convert.ToHexString(bytes).ToLowerInvariant();
}

/// <summary>
/// One object in an S3-compatible bucket (AWS S3, Cloudflare R2, MinIO, Backblaze B2,
/// Aliyun OSS S3 mode) using conditional PUT (If-Match / If-None-Match).
/// </summary>
public sealed class S3SyncBackend : ISyncConnectableBackend, IDisposable
{
    private const int MaxPayloadBytes = 64 * 1024 * 1024;
    private readonly HttpClient _client;
    private readonly bool _ownsClient;
    private readonly S3SyncOptions _options;
    private readonly Uri _targetUri;
    private readonly Func<DateTimeOffset> _now;

    public S3SyncBackend(S3SyncOptions options, HttpMessageHandler? handler = null, Func<DateTimeOffset>? now = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Endpoint is null || !options.Endpoint.IsAbsoluteUri ||
            options.Endpoint.Scheme is not ("http" or "https"))
            throw new ArgumentException(Localization.TCurrent("i18n.sync.s3.endpoint_invalid"), nameof(options));
        if (options.Endpoint.Scheme == "http" && !options.AllowInsecureHttp)
            throw new ArgumentException(Localization.TCurrent("i18n.sync.s3.https_required"), nameof(options));
        if (string.IsNullOrWhiteSpace(options.Bucket) || options.Bucket.IndexOfAny(['/', '\\', ' ', '\0', '\r', '\n']) >= 0)
            throw new ArgumentException(Localization.TCurrent("i18n.sync.s3.bucket_invalid"), nameof(options));
        if (string.IsNullOrWhiteSpace(options.Key) || options.Key.IndexOfAny(['\0', '\r', '\n']) >= 0)
            throw new ArgumentException(Localization.TCurrent("i18n.sync.s3.key_invalid"), nameof(options));
        if (string.IsNullOrWhiteSpace(options.AccessKey) || string.IsNullOrWhiteSpace(options.SecretKey))
            throw new ArgumentException(Localization.TCurrent("i18n.sync.s3.credentials_required"), nameof(options));
        _options = options with
        {
            Region = string.IsNullOrWhiteSpace(options.Region) ? "us-east-1" : options.Region.Trim(),
            Key = options.Key.Trim().TrimStart('/'),
        };
        _targetUri = BuildTargetUri(_options);
        _now = now ?? (() => DateTimeOffset.UtcNow);
        if (handler is null)
        {
            handler = new HttpClientHandler { AllowAutoRedirect = false };
            _ownsClient = true;
        }
        _client = new HttpClient(handler, disposeHandler: _ownsClient) { Timeout = TimeSpan.FromSeconds(60) };
    }

    public string Id => "s3";
    public Uri TargetUri => _targetUri;

    public async Task<SyncRemoteState?> FetchAsync(CancellationToken cancellationToken = default)
    {
        using var response = await SendAsync(HttpMethod.Get, null, null, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new SyncBackendException(Localization.FormatCurrent("i18n.sync.s3.auth_failed", (int)response.StatusCode));
        if (!response.IsSuccessStatusCode)
            throw new SyncBackendException(Localization.FormatCurrent("i18n.sync.s3.read_failed", (int)response.StatusCode));
        if (response.Content.Headers.ContentLength is > MaxPayloadBytes)
            throw new SyncBackendException(Localization.TCurrent("i18n.sync.s3.remote_too_large"));
        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        if (bytes.Length > MaxPayloadBytes) throw new SyncBackendException(Localization.TCurrent("i18n.sync.s3.remote_too_large"));
        return new SyncRemoteState(response.Headers.ETag?.ToString(), bytes);
    }

    public async Task<SyncPushResult> PushAsync(SyncRemoteState? expected, byte[] encryptedPayload,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(encryptedPayload);
        if (encryptedPayload.Length > MaxPayloadBytes) return SyncPushResult.Failed(Localization.TCurrent("i18n.sync.payload_too_large"));
        try
        {
            using var response = await SendAsync(HttpMethod.Put, encryptedPayload, request =>
            {
                request.Content!.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
                if (!string.IsNullOrEmpty(expected?.ETag))
                    request.Headers.TryAddWithoutValidation("If-Match", expected.ETag);
                else
                    request.Headers.TryAddWithoutValidation("If-None-Match", "*");
            }, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.PreconditionFailed or HttpStatusCode.Conflict)
                return SyncPushResult.ConflictResult();
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return SyncPushResult.Failed(Localization.FormatCurrent("i18n.sync.s3.auth_failed", (int)response.StatusCode));
            if (!response.IsSuccessStatusCode)
                return SyncPushResult.Failed(Localization.FormatCurrent("i18n.sync.s3.upload_failed", (int)response.StatusCode));
            return SyncPushResult.Ok(response.Headers.ETag?.ToString());
        }
        catch (SyncBackendException ex) { return SyncPushResult.Failed(ex.Message); }
        catch (HttpRequestException ex) { return SyncPushResult.Failed(Localization.FormatCurrent("i18n.sync.s3.network_error", ex.Message)); }
    }

    public async Task<string> TestAsync(CancellationToken cancellationToken = default)
    {
        using var response = await SendAsync(HttpMethod.Get, null, null, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new SyncBackendException(Localization.FormatCurrent("i18n.sync.s3.auth_failed", (int)response.StatusCode));
        if (response.IsSuccessStatusCode || response.StatusCode == HttpStatusCode.NotFound)
            return Localization.TCurrent("i18n.sync.s3.connect_success");
        throw new SyncBackendException(Localization.FormatCurrent("i18n.sync.s3.test_failed", (int)response.StatusCode));
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, byte[]? body,
        Action<HttpRequestMessage>? configure, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, _targetUri);
        if (body is not null) request.Content = new ByteArrayContent(body);
        configure?.Invoke(request);
        var payloadHash = S3Signer.PayloadHash(body);
        request.Headers.TryAddWithoutValidation("X-Amz-Content-Sha256", payloadHash);
        request.Headers.TryAddWithoutValidation("User-Agent", "Attoy");
        S3Signer.Sign(request, payloadHash, _options.AccessKey, _options.SecretKey, _options.Region, _now());
        return await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
    }

    private static Uri BuildTargetUri(S3SyncOptions options)
    {
        var builder = new UriBuilder(options.Endpoint) { Query = string.Empty, Fragment = string.Empty };
        var basePath = builder.Path.TrimEnd('/');
        var segments = new List<string>();
        if (!string.IsNullOrEmpty(basePath)) segments.Add(basePath.TrimStart('/'));
        if (options.PathStyle)
        {
            segments.Add(options.Bucket);
        }
        else
        {
            builder.Host = options.Bucket + "." + builder.Host;
        }
        segments.Add(options.Key.TrimStart('/'));
        var escaped = string.Join('/', segments.SelectMany(s => s.Split('/')).Where(s => s.Length > 0).Select(Uri.EscapeDataString));
        builder.Path = "/" + escaped;
        return builder.Uri;
    }

    public void Dispose()
    {
        if (_ownsClient) _client.Dispose();
    }
}
