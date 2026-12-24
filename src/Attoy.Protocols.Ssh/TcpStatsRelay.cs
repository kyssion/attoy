using System.Net;
using System.Net.Sockets;

namespace Attoy.Protocols.Ssh;

/// <summary>
/// Local TCP relay that counts accepted connections and bytes flowing through a forward.
/// Sits in front of a Tmds forward endpoint so all forward types share traffic stats.
/// </summary>
public sealed class TcpStatsRelay : IDisposable
{
    private readonly TcpListener _listener;
    private readonly string _targetHost;
    private readonly int _targetPort;
    private readonly CancellationTokenSource _cts = new();
    private int _disposed;

    private TcpStatsRelay(TcpListener listener, string targetHost, int targetPort)
    {
        _listener = listener;
        _targetHost = targetHost;
        _targetPort = targetPort;
    }

    public ForwardStats Stats { get; } = new();
    public EndPoint ListenEndPoint => _listener.LocalEndpoint;
    public int BoundPort => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public static TcpStatsRelay Start(IPEndPoint bind, string targetHost, int targetPort)
    {
        ArgumentNullException.ThrowIfNull(bind);
        var listener = new TcpListener(bind);
        listener.Start();
        var relay = new TcpStatsRelay(listener, targetHost, targetPort);
        _ = Task.Run(relay.AcceptLoopAsync);
        return relay;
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
                await upstream.ConnectAsync(_targetHost, _targetPort, _cts.Token);
                Stats.ConnectionAccepted();
                try
                {
                    await PumpAsync(client.GetStream(), upstream.GetStream(), _cts.Token);
                }
                finally
                {
                    Stats.ConnectionClosed();
                }
            }
            catch (Exception) { }
        }
    }

    private async Task PumpAsync(Stream client, Stream upstream, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var up = CopyAsync(client, upstream, Stats.AddUp, linked.Token);
        var down = CopyAsync(upstream, client, Stats.AddDown, linked.Token);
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

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try { _cts.Cancel(); } catch (Exception) { }
        try { _listener.Stop(); } catch (Exception) { }
        try { _cts.Dispose(); } catch (Exception) { }
    }
}
