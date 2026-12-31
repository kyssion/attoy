using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Attoy.Core.I18n;

namespace Attoy.Mcp;

/// <summary>
/// Minimal loopback-first MCP Streamable HTTP server built on TcpListener (no URL ACL or
/// admin rights required). Serves JSON-RPC on POST /mcp with bearer auth and
/// Mcp-Session-Id isolation. Request bodies and Authorization headers are never logged.
/// </summary>
public sealed class McpHttpServer : IDisposable
{
    private const int MaxHeaderBytes = 64 * 1024;
    private const int MaxBodyBytes = 4 * 1024 * 1024;
    private readonly McpServerOptions _options;
    private readonly IMcpToolHandler _handler;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentDictionary<string, McpProtocolSession> _sessions = new(StringComparer.Ordinal);
    private readonly string _expectedAuthorization;
    private bool _started;
    private bool _disposed;

    public McpHttpServer(McpServerOptions options, IMcpToolHandler handler)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _handler = handler ?? throw new ArgumentNullException(nameof(handler));
        if (string.IsNullOrWhiteSpace(options.BearerToken))
            throw new ArgumentException(Localization.TCurrent("i18n.mcp.http.bearer_token_required"), nameof(options));
        var address = ParseHost(options.ListenHost);
        var loopback = address.Equals(IPAddress.Loopback) || address.Equals(IPAddress.IPv6Loopback);
        if (!loopback && !options.AllowRemote)
            throw new InvalidOperationException(Localization.TCurrent("i18n.mcp.http.loopback_only"));
        if (!loopback && options.BearerToken.Length < 16)
            throw new InvalidOperationException(Localization.TCurrent("i18n.mcp.http.remote_token_too_short"));
        if (options.Port is < 0 or > 65535) throw new ArgumentOutOfRangeException(nameof(options), Localization.TCurrent("i18n.mcp.http.port_out_of_range"));
        _listener = new TcpListener(address, options.Port);
        _expectedAuthorization = "Bearer " + options.BearerToken.Trim();
    }

    public int BoundPort { get; private set; }
    public string Endpoint => $"http://{FormatHost(_options.ListenHost)}:{BoundPort}/mcp";
    public int SessionCount => _sessions.Count;

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_started) return;
        _listener.Start();
        BoundPort = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _started = true;
        _ = Task.Run(AcceptLoopAsync);
    }

    public bool RevokeSession(string sessionId) => _sessions.TryRemove(sessionId, out _);

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false); }
            catch (Exception) { break; }
            _ = Task.Run(() => HandleClientAsync(client));
        }
    }

    private async Task HandleClientAsync(TcpClient client)
    {
        using (client)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            try
            {
                var stream = client.GetStream();
                var (headerText, leftover) = await ReadHeadersAsync(stream, timeout.Token).ConfigureAwait(false);
                if (headerText is null)
                {
                    await WriteTextAsync(stream, 400, "Bad Request", "invalid HTTP request", timeout.Token).ConfigureAwait(false);
                    return;
                }
                var lines = headerText.Split("\r\n");
                var requestLine = lines[0].Split(' ');
                if (requestLine.Length < 3)
                {
                    await WriteTextAsync(stream, 400, "Bad Request", "invalid request line", timeout.Token).ConfigureAwait(false);
                    return;
                }
                var method = requestLine[0].ToUpperInvariant();
                var path = requestLine[1].Split('?', 2)[0];
                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var line in lines.Skip(1))
                {
                    var colon = line.IndexOf(':');
                    if (colon <= 0) continue;
                    headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
                }
                if (method == "OPTIONS")
                {
                    await WriteResponseAsync(stream, 204, "No Content", null, null, timeout.Token).ConfigureAwait(false);
                    return;
                }
                if (method != "POST" || path != "/mcp")
                {
                    await WriteTextAsync(stream, 404, "Not Found", "not found", timeout.Token).ConfigureAwait(false);
                    return;
                }
                var authorization = headers.GetValueOrDefault("Authorization") ?? string.Empty;
                var peer = client.Client.RemoteEndPoint as IPEndPoint;
                var isLoopbackPeer = peer is null || IPAddress.IsLoopback(peer.Address);
                var accessLevel = Authenticate(authorization, isLoopbackPeer);
                if (accessLevel is null)
                {
                    await WriteResponseAsync(stream, 401, "Unauthorized", "{\"error\":\"unauthorized\"}",
                        [("WWW-Authenticate", "Bearer")], timeout.Token).ConfigureAwait(false);
                    return;
                }
                var contentLength = 0;
                if (headers.TryGetValue("Content-Length", out var lengthText) &&
                    (!int.TryParse(lengthText, out contentLength) || contentLength < 0 || contentLength > MaxBodyBytes))
                {
                    await WriteTextAsync(stream, 413, "Payload Too Large", "payload too large", timeout.Token).ConfigureAwait(false);
                    return;
                }
                var body = await ReadBodyAsync(stream, leftover, contentLength, timeout.Token).ConfigureAwait(false);
                if (body.Length > MaxBodyBytes)
                {
                    await WriteTextAsync(stream, 413, "Payload Too Large", "payload too large", timeout.Token).ConfigureAwait(false);
                    return;
                }
                var bodyText = Encoding.UTF8.GetString(body);
                var sessionId = headers.GetValueOrDefault("Mcp-Session-Id");
                McpProtocolSession? session = null;
                string? newSessionId = null;
                if (!string.IsNullOrWhiteSpace(sessionId))
                {
                    if (!_sessions.TryGetValue(sessionId, out session))
                    {
                        await WriteTextAsync(stream, 404, "Not Found", "unknown Mcp-Session-Id", timeout.Token).ConfigureAwait(false);
                        return;
                    }
                }
                else
                {
                    if (!IsInitializeRequest(bodyText))
                    {
                        await WriteTextAsync(stream, 400, "Bad Request", "Mcp-Session-Id is required after initialize", timeout.Token).ConfigureAwait(false);
                        return;
                    }
                    session = new McpProtocolSession(_handler, accessLevel.Value, _options.AuditSink,
                        null, _options.Name, _options.Version);
                    newSessionId = session.SessionId;
                    _sessions[newSessionId] = session;
                }
                var response = await session.HandleJsonLineAsync(bodyText, timeout.Token).ConfigureAwait(false);
                if (response is null)
                {
                    await WriteResponseAsync(stream, 202, "Accepted", null,
                        newSessionId is null ? null : [("Mcp-Session-Id", newSessionId)], timeout.Token).ConfigureAwait(false);
                    return;
                }
                await WriteResponseAsync(stream, 200, "OK", response,
                    newSessionId is null ? null : [("Mcp-Session-Id", newSessionId)], timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch (IOException) { }
            catch (Exception)
            {
                try
                {
                    var stream = client.GetStream();
                    await WriteTextAsync(stream, 500, "Internal Server Error", "internal error", CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception) { }
            }
        }
    }

    private static bool IsInitializeRequest(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.ValueKind == JsonValueKind.Object &&
                   document.RootElement.TryGetProperty("method", out var method) &&
                   method.ValueKind == JsonValueKind.String &&
                   method.GetString() == "initialize";
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private McpAccessLevel? Authenticate(string authorization, bool isLoopbackPeer)
    {
        if (FixedTimeEquals(authorization, _expectedAuthorization))
        {
            // The primary token is loopback-only; remote clients must use a named token.
            return isLoopbackPeer ? _options.AccessLevel : null;
        }
        if (_options.NamedTokens is not { } store) return null;
        const string prefix = "Bearer ";
        if (!authorization.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
        var token = store.Authenticate(authorization[prefix.Length..]);
        return token?.AccessLevel;
    }

    private static bool FixedTimeEquals(string left, string right)
    {
        var a = Encoding.UTF8.GetBytes(left);
        var b = Encoding.UTF8.GetBytes(right);
        return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    }

    private static async Task<(string? HeaderText, byte[] Leftover)> ReadHeadersAsync(Stream stream, CancellationToken ct)
    {
        var buffer = new byte[4096];
        using var collected = new MemoryStream();
        while (collected.Length < MaxHeaderBytes)
        {
            var read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (read <= 0) return (null, []);
            collected.Write(buffer, 0, read);
            var bytes = collected.ToArray();
            var end = FindHeaderEnd(bytes);
            if (end >= 0)
            {
                var headerText = Encoding.ASCII.GetString(bytes, 0, end);
                var leftover = bytes[(end + 4)..];
                return (headerText, leftover);
            }
        }
        throw new IOException("HTTP headers too large");
    }

    private static int FindHeaderEnd(byte[] bytes)
    {
        for (var i = 0; i <= bytes.Length - 4; i++)
            if (bytes[i] == (byte)'\r' && bytes[i + 1] == (byte)'\n' &&
                bytes[i + 2] == (byte)'\r' && bytes[i + 3] == (byte)'\n')
                return i;
        return -1;
    }

    private static async Task<byte[]> ReadBodyAsync(Stream stream, byte[] leftover, int contentLength, CancellationToken ct)
    {
        if (contentLength <= 0) return [];
        if (leftover.Length >= contentLength) return leftover[..contentLength];
        var body = new byte[contentLength];
        leftover.CopyTo(body, 0);
        var offset = leftover.Length;
        while (offset < contentLength)
        {
            var read = await stream.ReadAsync(body.AsMemory(offset, contentLength - offset), ct).ConfigureAwait(false);
            if (read <= 0) break;
            offset += read;
        }
        return offset == contentLength ? body : body[..offset];
    }

    private static async Task WriteTextAsync(Stream stream, int status, string reason, string text, CancellationToken ct) =>
        await WriteResponseAsync(stream, status, reason, text, null, ct).ConfigureAwait(false);

    private static async Task WriteResponseAsync(Stream stream, int status, string reason, string? body,
        IEnumerable<(string Name, string Value)>? extraHeaders, CancellationToken ct)
    {
        var bodyBytes = body is null ? [] : Encoding.UTF8.GetBytes(body);
        var builder = new StringBuilder();
        builder.Append("HTTP/1.1 ").Append(status).Append(' ').Append(reason).Append("\r\n");
        builder.Append("Connection: close\r\n");
        if (body is not null) builder.Append("Content-Type: application/json; charset=utf-8\r\n");
        builder.Append("Content-Length: ").Append(bodyBytes.Length).Append("\r\n");
        if (extraHeaders is not null)
            foreach (var (name, value) in extraHeaders)
                builder.Append(name).Append(": ").Append(value).Append("\r\n");
        builder.Append("\r\n");
        await stream.WriteAsync(Encoding.ASCII.GetBytes(builder.ToString()), ct).ConfigureAwait(false);
        if (bodyBytes.Length > 0) await stream.WriteAsync(bodyBytes, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private static IPAddress ParseHost(string host)
    {
        var value = (host ?? string.Empty).Trim();
        if (value is "" or "localhost" or "127.0.0.1") return IPAddress.Loopback;
        if (value is "::1" or "[::1]") return IPAddress.IPv6Loopback;
        if (value is "*" or "0.0.0.0") return IPAddress.Any;
        if (value == "::") return IPAddress.IPv6Any;
        return IPAddress.TryParse(value, out var parsed)
            ? parsed
            : throw new ArgumentException(Localization.TCurrent("i18n.mcp.http.listen_host_invalid"), nameof(host));
    }

    private static string FormatHost(string host)
    {
        var value = string.IsNullOrWhiteSpace(host) ? "127.0.0.1" : host.Trim();
        return value.Contains(':') && !value.StartsWith('[') ? "[" + value + "]" : value;
    }

    public void Stop()
    {
        if (!_started) return;
        _started = false;
        try { _cts.Cancel(); } catch (Exception) { }
        try { _listener.Stop(); } catch (Exception) { }
        _sessions.Clear();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        _cts.Dispose();
    }
}
