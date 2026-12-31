using System.Net;
using System.Net.Sockets;
using System.Text;
using Attoy.Core.I18n;

namespace Attoy.Protocols.Ssh;

/// <summary>
/// Local loopback listener that tunnels accepted connections through an outbound SOCKS5 or
/// HTTP CONNECT proxy to a fixed target, allowing the SSH client to dial 127.0.0.1.
/// </summary>
public sealed class ProxyTunnelBridge : IDisposable
{
    private readonly TcpListener _listener;
    private readonly SshOutboundProxy _proxy;
    private readonly string _targetHost;
    private readonly int _targetPort;
    private readonly CancellationTokenSource _cts = new();
    private readonly ForwardStats _stats = new();
    private int _disposed;

    private ProxyTunnelBridge(TcpListener listener, SshOutboundProxy proxy, string targetHost, int targetPort)
    {
        _listener = listener;
        _proxy = proxy;
        _targetHost = targetHost;
        _targetPort = targetPort;
    }

    public int BoundPort => ((IPEndPoint)_listener.LocalEndpoint).Port;
    public ForwardStats Stats => _stats;

    public static ProxyTunnelBridge Start(SshOutboundProxy proxy, string targetHost, int targetPort)
    {
        ArgumentNullException.ThrowIfNull(proxy);
        if (string.IsNullOrWhiteSpace(proxy.Host)) throw new ArgumentException("proxy host is required", nameof(proxy));
        if (proxy.Port is < 1 or > 65535) throw new ArgumentException("proxy port is invalid", nameof(proxy));
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var bridge = new ProxyTunnelBridge(listener, proxy, targetHost, targetPort);
        _ = Task.Run(bridge.AcceptLoopAsync);
        return bridge;
    }

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(_cts.Token); }
            catch (Exception) { break; }
            _ = HandleClientAsync(client);
        }
    }

    private async Task HandleClientAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                using var upstream = new TcpClient();
                await upstream.ConnectAsync(_proxy.Host, _proxy.Port, _cts.Token);
                var remote = upstream.GetStream();
                byte[] leftover = [];
                if (_proxy.Type == SshProxyType.Socks5)
                    await Socks5HandshakeAsync(remote, _targetHost, _targetPort, _proxy.Username, _proxy.Password, _cts.Token);
                else
                    leftover = await HttpConnectHandshakeAsync(remote, _targetHost, _targetPort, _proxy.Username, _proxy.Password, _cts.Token);
                _stats.ConnectionAccepted();
                try
                {
                    var clientStream = client.GetStream();
                    // A proxy may coalesce its CONNECT response with the first bytes from the
                    // target (for SSH, the server banner). Those bytes were already read while
                    // parsing headers and must be forwarded before the bidirectional pump starts.
                    if (leftover.Length > 0)
                        await clientStream.WriteAsync(leftover, _cts.Token);
                    await PumpAsync(clientStream, remote, _cts.Token);
                }
                finally
                {
                    _stats.ConnectionClosed();
                }
            }
            catch (Exception) { }
        }
    }

    private async Task PumpAsync(Stream client, Stream remote, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var up = CopyAsync(client, remote, _stats.AddUp, linked.Token);
        var down = CopyAsync(remote, client, _stats.AddDown, linked.Token);
        await Task.WhenAny(up, down);
        try { linked.Cancel(); } catch (Exception) { }
        try { await Task.WhenAll(up, down); } catch (Exception) { }
    }

    private static async Task CopyAsync(Stream source, Stream target, Action<long> onBytes, CancellationToken cancellationToken)
    {
        var buffer = new byte[16 * 1024];
        try
        {
            while (true)
            {
                var read = await source.ReadAsync(buffer, cancellationToken);
                if (read <= 0) break;
                await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                await target.FlushAsync(cancellationToken);
                onBytes(read);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException) { }
    }

    private static async Task Socks5HandshakeAsync(Stream stream, string host, int port, string? username, string? password, CancellationToken ct)
    {
        var useAuth = !string.IsNullOrEmpty(username);
        var methods = useAuth ? new byte[] { 0x00, 0x02 } : new byte[] { 0x00 };
        var greeting = new byte[2 + methods.Length];
        greeting[0] = 0x05;
        greeting[1] = (byte)methods.Length;
        methods.CopyTo(greeting, 2);
        await stream.WriteAsync(greeting, ct);
        var reply = await ReadExactAsync(stream, 2, ct);
        if (reply[0] != 0x05) throw new IOException(Localization.TCurrent("i18n.protocols.proxy.socks5_version_mismatch"));
        if (reply[1] == 0xFF) throw new IOException(Localization.TCurrent("i18n.protocols.proxy.socks5_auth_rejected"));
        if (reply[1] == 0x02)
        {
            if (!useAuth) throw new IOException(Localization.TCurrent("i18n.protocols.proxy.socks5_auth_required"));
            var user = Encoding.UTF8.GetBytes(username!);
            var pass = Encoding.UTF8.GetBytes(password ?? string.Empty);
            if (user.Length > 255 || pass.Length > 255) throw new IOException(Localization.TCurrent("i18n.protocols.proxy.socks5_credentials_too_long"));
            var auth = new byte[3 + user.Length + pass.Length];
            auth[0] = 0x01;
            auth[1] = (byte)user.Length;
            user.CopyTo(auth, 2);
            auth[2 + user.Length] = (byte)pass.Length;
            pass.CopyTo(auth, 3 + user.Length);
            await stream.WriteAsync(auth, ct);
            var authReply = await ReadExactAsync(stream, 2, ct);
            if (authReply[1] != 0x00) throw new IOException(Localization.TCurrent("i18n.protocols.proxy.socks5_auth_failed"));
        }
        else if (reply[1] != 0x00)
        {
            throw new IOException(Localization.TCurrent("i18n.protocols.proxy.socks5_unsupported_auth_method"));
        }

        var hostBytes = Encoding.UTF8.GetBytes(host);
        if (hostBytes.Length == 0 || hostBytes.Length > 255) throw new IOException(Localization.TCurrent("i18n.protocols.proxy.socks5_invalid_target_host"));
        var request = new byte[7 + hostBytes.Length];
        request[0] = 0x05;
        request[1] = 0x01; // CONNECT
        request[2] = 0x00;
        request[3] = 0x03; // domain name
        request[4] = (byte)hostBytes.Length;
        hostBytes.CopyTo(request, 5);
        request[5 + hostBytes.Length] = (byte)(port >> 8);
        request[6 + hostBytes.Length] = (byte)(port & 0xFF);
        await stream.WriteAsync(request, ct);
        var connectReply = await ReadExactAsync(stream, 4, ct);
        if (connectReply[0] != 0x05 || connectReply[1] != 0x00)
            throw new IOException(Localization.FormatCurrent("i18n.protocols.proxy.socks5_connect_failed", connectReply[1]));
        var addressBytes = connectReply[3] switch
        {
            0x01 => 4 + 2,
            0x04 => 16 + 2,
            0x03 => (await ReadExactAsync(stream, 1, ct))[0] + 2,
            _ => throw new IOException(Localization.TCurrent("i18n.protocols.proxy.socks5_unknown_address_type")),
        };
        await ReadExactAsync(stream, addressBytes, ct);
    }

    private static async Task<byte[]> HttpConnectHandshakeAsync(Stream stream, string host, int port, string? username, string? password, CancellationToken ct)
    {
        var target = host.Contains(':') && !host.StartsWith('[') ? $"[{host}]:{port}" : $"{host}:{port}";
        var builder = new StringBuilder();
        builder.Append($"CONNECT {target} HTTP/1.1\r\nHost: {target}\r\n");
        if (!string.IsNullOrEmpty(username))
        {
            var token = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{password ?? string.Empty}"));
            builder.Append($"Proxy-Authorization: Basic {token}\r\n");
        }
        builder.Append("\r\n");
        await stream.WriteAsync(Encoding.ASCII.GetBytes(builder.ToString()), ct);
        var (header, leftover) = await ReadHeadersAsync(stream, ct);
        var firstLine = header.Split("\r\n", StringSplitOptions.None)[0];
        if (!firstLine.Contains(" 200", StringComparison.Ordinal))
            throw new IOException(Localization.FormatCurrent("i18n.protocols.proxy.http_connect_failed", firstLine));
        return leftover;
    }

    private static async Task<(string Header, byte[] Leftover)> ReadHeadersAsync(Stream stream, CancellationToken ct)
    {
        var buffer = new byte[4096];
        using var ms = new MemoryStream();
        while (ms.Length < 32 * 1024)
        {
            var read = await stream.ReadAsync(buffer, ct);
            if (read <= 0) throw new IOException(Localization.TCurrent("i18n.protocols.proxy.connection_closed_early"));
            ms.Write(buffer, 0, read);
            var bytes = ms.ToArray();
            var end = FindHeaderEnd(bytes);
            if (end >= 0)
            {
                var header = Encoding.ASCII.GetString(bytes, 0, end);
                var leftover = bytes[(end + 4)..];
                return (header, leftover);
            }
        }
        throw new IOException(Localization.TCurrent("i18n.protocols.proxy.response_headers_too_long"));
    }

    private static int FindHeaderEnd(byte[] bytes)
    {
        for (var i = 0; i <= bytes.Length - 4; i++)
        {
            if (bytes[i] == (byte)'\r' && bytes[i + 1] == (byte)'\n' &&
                bytes[i + 2] == (byte)'\r' && bytes[i + 3] == (byte)'\n')
                return i;
        }
        return -1;
    }

    private static async Task<byte[]> ReadExactAsync(Stream stream, int count, CancellationToken ct)
    {
        var result = new byte[count];
        var offset = 0;
        while (offset < count)
        {
            var read = await stream.ReadAsync(result.AsMemory(offset, count - offset), ct);
            if (read <= 0) throw new IOException(Localization.TCurrent("i18n.protocols.proxy.connection_closed_early"));
            offset += read;
        }
        return result;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try { _cts.Cancel(); } catch (Exception) { }
        try { _listener.Stop(); } catch (Exception) { }
        try { _cts.Dispose(); } catch (Exception) { }
    }
}
