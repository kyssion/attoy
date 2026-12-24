using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Attoy.Protocols.Ssh;

public sealed class ForwardStats
{
    private long _accepted;
    private long _active;
    private long _bytesUp;
    private long _bytesDown;

    public long Accepted => Interlocked.Read(ref _accepted);
    public long Active => Interlocked.Read(ref _active);
    public long BytesUp => Interlocked.Read(ref _bytesUp);
    public long BytesDown => Interlocked.Read(ref _bytesDown);

    public void ConnectionAccepted()
    {
        Interlocked.Increment(ref _accepted);
        Interlocked.Increment(ref _active);
    }

    public void ConnectionClosed() => Interlocked.Decrement(ref _active);
    public void AddUp(long bytes) => Interlocked.Add(ref _bytesUp, bytes);
    public void AddDown(long bytes) => Interlocked.Add(ref _bytesDown, bytes);
}

/// <summary>
/// Local HTTP CONNECT proxy forwarding each tunnel through an injected remote TCP connector
/// (SSH direct-tcpip or a test echo endpoint). Tracks accepted/active connections and bytes.
/// </summary>
public sealed class HttpConnectForward : IDisposable
{
    private readonly TcpListener _listener;
    private readonly Func<string, int, CancellationToken, Task<Stream>> _connector;
    private readonly CancellationTokenSource _cts = new();
    private readonly ForwardStats _stats = new();
    private Task? _acceptLoop;
    private int _disposed;

    private HttpConnectForward(TcpListener listener, Func<string, int, CancellationToken, Task<Stream>> connector)
    {
        _listener = listener;
        _connector = connector;
    }

    public EndPoint ListenEndPoint => _listener.LocalEndpoint;
    public ForwardStats Stats => _stats;

    public static HttpConnectForward Start(IPEndPoint bind, Func<string, int, CancellationToken, Task<Stream>> connector)
    {
        ArgumentNullException.ThrowIfNull(bind);
        ArgumentNullException.ThrowIfNull(connector);
        var listener = new TcpListener(bind);
        listener.Start();
        var server = new HttpConnectForward(listener, connector);
        server._acceptLoop = Task.Run(server.AcceptLoopAsync);
        return server;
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
                var clientStream = client.GetStream();
                var header = await ReadHeadersAsync(clientStream, _cts.Token);
                if (header is null) return;
                var firstLine = header.Split("\r\n", StringSplitOptions.None)[0];
                var parts = firstLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2 || !parts[0].Equals("CONNECT", StringComparison.OrdinalIgnoreCase))
                {
                    await WriteAsync(clientStream, "HTTP/1.1 405 Method Not Allowed\r\nConnection: close\r\n\r\n", _cts.Token);
                    return;
                }
                if (!TryParseTarget(parts[1], out var host, out var port))
                {
                    await WriteAsync(clientStream, "HTTP/1.1 400 Bad Request\r\nConnection: close\r\n\r\n", _cts.Token);
                    return;
                }
                Stream? remote;
                try { remote = await _connector(host, port, _cts.Token); }
                catch (Exception)
                {
                    await WriteAsync(clientStream, "HTTP/1.1 502 Bad Gateway\r\nConnection: close\r\n\r\n", _cts.Token);
                    return;
                }
                await using (remote)
                {
                    _stats.ConnectionAccepted();
                    try
                    {
                        await WriteAsync(clientStream, "HTTP/1.1 200 Connection Established\r\nProxy-Agent: Attoy\r\n\r\n", _cts.Token);
                        await PumpAsync(clientStream, remote, _cts.Token);
                    }
                    finally
                    {
                        _stats.ConnectionClosed();
                    }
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

    private static async Task<string?> ReadHeadersAsync(Stream stream, CancellationToken cancellationToken)
    {
        var buffer = new byte[4096];
        var accumulated = new MemoryStream();
        while (accumulated.Length < 32 * 1024)
        {
            var read = await stream.ReadAsync(buffer, cancellationToken);
            if (read <= 0) return null;
            accumulated.Write(buffer, 0, read);
            var bytes = accumulated.ToArray();
            var text = Encoding.ASCII.GetString(bytes);
            if (text.Contains("\r\n\r\n", StringComparison.Ordinal)) return text;
        }
        return null;
    }

    private static async Task WriteAsync(Stream stream, string text, CancellationToken cancellationToken)
    {
        var bytes = Encoding.ASCII.GetBytes(text);
        await stream.WriteAsync(bytes, cancellationToken);
        await stream.FlushAsync(cancellationToken);
    }

    private static bool TryParseTarget(string target, out string host, out int port)
    {
        host = string.Empty;
        port = 0;
        if (target.StartsWith('['))
        {
            var close = target.IndexOf(']');
            if (close <= 1 || close + 1 >= target.Length || target[close + 1] != ':') return false;
            host = target[1..close];
            return int.TryParse(target[(close + 2)..], out port) && port is > 0 and <= 65535;
        }
        var colon = target.LastIndexOf(':');
        if (colon <= 0 || colon == target.Length - 1) return false;
        host = target[..colon];
        return !string.IsNullOrWhiteSpace(host) && int.TryParse(target[(colon + 1)..], out port) && port is > 0 and <= 65535;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try { _cts.Cancel(); } catch (Exception) { }
        try { _listener.Stop(); } catch (Exception) { }
        try { _cts.Dispose(); } catch (Exception) { }
    }
}
