using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Attoy.Core.I18n;

namespace Attoy.Protocols.Ssh;

/// <summary>
/// Runs an OpenSSH-style ProxyCommand (stdio tunnel) and exposes it as a local loopback
/// listener so the SSH client can dial 127.0.0.1:port. Target arguments are validated
/// and substituted (%h/%p/%r/%%).
/// </summary>
public sealed class ProcessProxyBridge : IDisposable
{
    private readonly TcpListener _listener;
    private readonly string _command;
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentDictionary<int, Process> _processes = new();
    private readonly ForwardStats _stats = new();
    private int _disposed;

    private ProcessProxyBridge(TcpListener listener, string command)
    {
        _listener = listener;
        _command = command;
    }

    public int BoundPort => ((IPEndPoint)_listener.LocalEndpoint).Port;
    public ForwardStats Stats => _stats;

    public static ProcessProxyBridge Start(string template, string host, int port, string user)
    {
        var command = ExpandCommand(template, host, port.ToString(), user);
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var bridge = new ProcessProxyBridge(listener, command);
        _ = Task.Run(bridge.AcceptLoopAsync);
        return bridge;
    }

    public static string ExpandCommand(string template, string host, string port, string user)
    {
        if (string.IsNullOrWhiteSpace(template)) throw new ArgumentException(Localization.TCurrent("i18n.protocols.process_proxy.empty_command"));
        if (host.StartsWith('-') || user.StartsWith('-'))
            throw new ArgumentException(Localization.TCurrent("i18n.protocols.process_proxy.leading_dash"));
        if (host.Any(char.IsWhiteSpace) || user.Any(char.IsWhiteSpace) || host.Any(char.IsControl) || user.Any(char.IsControl) ||
            port.Length == 0 || port.Any(c => !char.IsAsciiDigit(c)))
            throw new ArgumentException(Localization.TCurrent("i18n.protocols.process_proxy.invalid_arguments"));
        return template
            .Replace("%%", "\u0001")
            .Replace("%h", host)
            .Replace("%p", port)
            .Replace("%r", user)
            .Replace("\u0001", "%");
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
            Process? process = null;
            try
            {
                var psi = new ProcessStartInfo
                {
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                if (OperatingSystem.IsWindows())
                {
                    psi.FileName = "cmd.exe";
                    psi.ArgumentList.Add("/c");
                    psi.ArgumentList.Add(_command);
                }
                else
                {
                    psi.FileName = "/bin/sh";
                    psi.ArgumentList.Add("-c");
                    psi.ArgumentList.Add(_command);
                }
                process = Process.Start(psi) ?? throw new IOException(Localization.TCurrent("i18n.protocols.process_proxy.start_failed"));
                _processes[process.Id] = process;
                process.ErrorDataReceived += (_, _) => { };
                process.BeginErrorReadLine();
                var clientStream = client.GetStream();
                var stdin = process.StandardInput.BaseStream;
                var stdout = process.StandardOutput.BaseStream;
                var token = _cts.Token;
                var upload = clientStream.CopyToAsync(stdin, token).ContinueWith(_ =>
                {
                    try { stdin.Close(); } catch (Exception) { }
                }, TaskScheduler.Default);
                var download = stdout.CopyToAsync(clientStream, token);
                await Task.WhenAny(upload, download);
                try { process.Kill(entireProcessTree: true); } catch (Exception) { }
                try { await Task.WhenAny(Task.WhenAll(upload, download), Task.Delay(500)); } catch (Exception) { }
            }
            catch (Exception) { }
            finally
            {
                if (process is not null)
                {
                    _processes.TryRemove(process.Id, out _);
                    try { process.Dispose(); } catch (Exception) { }
                }
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try { _cts.Cancel(); } catch (Exception) { }
        try { _listener.Stop(); } catch (Exception) { }
        foreach (var pair in _processes)
        {
            try { pair.Value.Kill(entireProcessTree: true); } catch (Exception) { }
            try { pair.Value.Dispose(); } catch (Exception) { }
        }
        _processes.Clear();
        try { _cts.Dispose(); } catch (Exception) { }
    }
}
