using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.IO.Pipes;

namespace Attoy.App.Services;

/// <summary>
/// Data-directory-scoped single-instance rendezvous. The first process listens on a Unix
/// domain socket (or Windows named pipe); later processes forward their launch arguments
/// and exit so the primary process can create/focus windows deterministically.
/// </summary>
public sealed class SingleInstanceListener : IDisposable
{
    private readonly string _endpoint;
    private readonly bool _usePipe;
    private readonly Action<IReadOnlyList<string>> _onArgs;
    private readonly CancellationTokenSource _cts = new();
    private Socket? _socket;
    private Task? _acceptLoop;
    private readonly ManualResetEventSlim _pipeReady = new(false);
    private bool _disposed;

    internal SingleInstanceListener(string endpoint, bool usePipe, Action<IReadOnlyList<string>> onArgs)
    {
        _endpoint = endpoint;
        _usePipe = usePipe;
        _onArgs = onArgs;
    }

    internal void StartUnix()
    {
        _socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        _socket.Bind(new UnixDomainSocketEndPoint(_endpoint));
        _socket.Listen(8);
        _acceptLoop = Task.Run(AcceptUnixAsync);
    }

    internal void StartPipe()
    {
        _acceptLoop = Task.Run(AcceptPipeAsync);
        _pipeReady.Wait(TimeSpan.FromSeconds(2));
    }

    private async Task AcceptUnixAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                var client = await _socket!.AcceptAsync(_cts.Token);
                _ = Task.Run(() => HandleUnixClientAsync(client));
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) when (_cts.IsCancellationRequested) { break; }
            catch (SocketException) { await Task.Delay(50, _cts.Token).ContinueWith(_ => { }); }
        }
    }

    private async Task HandleUnixClientAsync(Socket client)
    {
        using (client)
        {
            try
            {
                var args = await SingleInstanceProtocol.ReadAsync(client, _cts.Token);
                if (args is not null) _onArgs(args);
                var ok = Encoding.UTF8.GetBytes("ok");
                await client.SendAsync(ok, SocketFlags.None, _cts.Token);
            }
            catch (Exception) { }
        }
    }

    private async Task AcceptPipeAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(
                    _endpoint, PipeDirection.InOut, 8, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                _pipeReady.Set();
                await server.WaitForConnectionAsync(_cts.Token);
                var args = await SingleInstanceProtocol.ReadAsync(server, _cts.Token);
                if (args is not null) _onArgs(args);
                await server.WriteAsync("ok"u8.ToArray(), _cts.Token);
                await server.FlushAsync(_cts.Token);
            }
            catch (OperationCanceledException) { break; }
            catch (IOException) { if (_cts.IsCancellationRequested) break; }
            catch (Exception) { if (_cts.IsCancellationRequested) break; }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _cts.Cancel(); } catch (Exception) { }
        try { _socket?.Dispose(); } catch (Exception) { }
        if (!_usePipe)
        {
            try { if (File.Exists(_endpoint)) File.Delete(_endpoint); } catch (Exception) { }
        }
        try { _cts.Dispose(); } catch (Exception) { }
        try { _pipeReady.Dispose(); } catch (Exception) { }
    }
}

public static class SingleInstance
{
    public static string EndpointFor(string dataDirectory)
    {
        var normalized = Path.GetFullPath(dataDirectory);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)))[..16].ToLowerInvariant();
        if (OperatingSystem.IsWindows()) return "attoy-" + hash;
        return Path.Combine(Path.GetTempPath(), "attoy-" + hash + ".sock");
    }

    /// <summary>Forwards launch args to the already-running primary instance.</summary>
    public static bool TrySend(string dataDirectory, IReadOnlyList<string> args)
    {
        var endpoint = EndpointFor(dataDirectory);
        var payload = JsonSerializer.SerializeToUtf8Bytes(args.ToArray());
        if (OperatingSystem.IsWindows())
        {
            try
            {
                using var client = new NamedPipeClientStream(".", endpoint, PipeDirection.InOut);
                client.Connect(350);
                SingleInstanceProtocol.WriteLengthPrefixed(client, payload);
                client.Flush();
                SingleInstanceProtocol.ReadResponse(client);
                return true;
            }
            catch (Exception) { return false; }
        }
        if (!File.Exists(endpoint)) return false;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                socket.Connect(new UnixDomainSocketEndPoint(endpoint));
                var frame = new byte[4 + payload.Length];
                BitConverter.TryWriteBytes(frame.AsSpan(0, 4), payload.Length);
                payload.CopyTo(frame, 4);
                socket.Send(frame);
                var response = new byte[2];
                var received = 0;
                while (received < response.Length)
                {
                    var read = socket.Receive(response, received, response.Length - received, SocketFlags.None);
                    if (read <= 0) break;
                    received += read;
                }
                return true;
            }
            catch (Exception)
            {
                Thread.Sleep(60);
            }
        }
        return false;
    }

    /// <summary>Starts the listener; returns null when another reachable primary already owns the endpoint.</summary>
    public static SingleInstanceListener? TryListen(string dataDirectory, Action<IReadOnlyList<string>> onArgs)
    {
        var endpoint = EndpointFor(dataDirectory);
        if (OperatingSystem.IsWindows())
        {
            try
            {
                using var probe = new NamedPipeClientStream(".", endpoint, PipeDirection.InOut);
                probe.Connect(80);
                return null;
            }
            catch (Exception) { }
            var listener = new SingleInstanceListener(endpoint, usePipe: true, onArgs);
            listener.StartPipe();
            return listener;
        }
        if (File.Exists(endpoint))
        {
            try
            {
                using var probe = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                probe.Connect(new UnixDomainSocketEndPoint(endpoint));
                return null;
            }
            catch (Exception)
            {
                try { File.Delete(endpoint); } catch (Exception) { }
            }
        }
        try
        {
            var listener = new SingleInstanceListener(endpoint, usePipe: false, onArgs);
            listener.StartUnix();
            return listener;
        }
        catch (Exception)
        {
            return null;
        }
    }
}

internal static class SingleInstanceProtocol
{
    public static void WriteLengthPrefixed(Stream stream, byte[] payload)
    {
        Span<byte> header = stackalloc byte[4];
        BitConverter.TryWriteBytes(header, payload.Length);
        stream.Write(header);
        stream.Write(payload);
    }

    public static async Task<IReadOnlyList<string>?> ReadAsync(Socket socket, CancellationToken token)
    {
        var header = new byte[4];
        var received = 0;
        while (received < 4)
        {
            var read = await socket.ReceiveAsync(header.AsMemory(received, 4 - received), SocketFlags.None, token);
            if (read <= 0) return null;
            received += read;
        }
        var length = BitConverter.ToInt32(header, 0);
        if (length is <= 0 or > 64 * 1024) return null;
        var payload = new byte[length];
        received = 0;
        while (received < length)
        {
            var read = await socket.ReceiveAsync(payload.AsMemory(received, length - received), SocketFlags.None, token);
            if (read <= 0) return null;
            received += read;
        }
        return JsonSerializer.Deserialize<string[]>(payload) ?? [];
    }

    public static async Task<IReadOnlyList<string>?> ReadAsync(Stream stream, CancellationToken token)
    {
        var header = new byte[4];
        await ReadExactAsync(stream, header, token);
        var length = BitConverter.ToInt32(header, 0);
        if (length is <= 0 or > 64 * 1024) return null;
        var payload = new byte[length];
        await ReadExactAsync(stream, payload, token);
        return JsonSerializer.Deserialize<string[]>(payload) ?? [];
    }

    private static async Task ReadExactAsync(Stream stream, byte[] buffer, CancellationToken token)
    {
        var received = 0;
        while (received < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(received, buffer.Length - received), token);
            if (read <= 0) throw new EndOfStreamException();
            received += read;
        }
    }

    public static void ReadResponse(Stream stream)
    {
        Span<byte> response = stackalloc byte[2];
        var received = 0;
        while (received < 2)
        {
            var read = stream.Read(response[received..]);
            if (read <= 0) break;
            received += read;
        }
    }
}

/// <summary>Bridges the process-wide listener started in Program.Main to the UI dispatcher.</summary>
public static class SingleInstanceRuntime
{
    private static readonly object Gate = new();
    private static readonly List<IReadOnlyList<string>> Pending = [];
    private static SingleInstanceListener? _listener;
    private static Action<IReadOnlyList<string>>? _handler;
    private static bool _started;

    public static bool Start(string dataDirectory)
    {
        lock (Gate)
        {
            if (_started) return _listener is not null;
            _started = true;
            _listener = SingleInstance.TryListen(dataDirectory, OnArgs);
            return _listener is not null;
        }
    }

    public static void SetHandler(Action<IReadOnlyList<string>> handler)
    {
        List<IReadOnlyList<string>> flush;
        lock (Gate)
        {
            _handler = handler;
            flush = [.. Pending];
            Pending.Clear();
        }
        foreach (var args in flush) handler(args);
    }

    private static void OnArgs(IReadOnlyList<string> args)
    {
        Action<IReadOnlyList<string>>? handler;
        lock (Gate)
        {
            handler = _handler;
            if (handler is null)
            {
                if (Pending.Count < 32) Pending.Add(args);
                return;
            }
        }
        handler(args);
    }

    public static void Stop()
    {
        lock (Gate)
        {
            _listener?.Dispose();
            _listener = null;
            _handler = null;
            _started = false;
        }
    }
}
