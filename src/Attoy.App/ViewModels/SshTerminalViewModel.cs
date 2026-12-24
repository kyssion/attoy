using Attoy.Core.Hosts;
using Attoy.Protocols.Ssh;

namespace Attoy.App.ViewModels;

/// <summary>Runs an interactive SSH shell through Attoy.Protocols.Ssh and renders it in the terminal engine.</summary>
public sealed class SshTerminalViewModel : TerminalSessionViewModel
{
    private readonly Host _host;
    private readonly TmdsSshSession _session;
    private SshShell? _shell;
    private CancellationTokenSource? _cts;
    private Task? _readLoop;

    public SshTerminalViewModel(Host host, SshConnectOptions options)
    {
        _host = host;
        _session = new TmdsSshSession(options);
        StatusText = $"正在准备连接 {host.Address}:{host.Port}…";
    }

    public override string Title => $"SSH · {_host.Label}";
    public override string Subtitle => $"{_host.User}@{_host.Address}:{_host.Port}";

    /// <summary>True after the SSH transport and interactive shell were opened successfully.</summary>
    public bool IsConnected { get; private set; }

    public override async Task StartAsync()
    {
        if (_shell is not null) return;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        try
        {
            Post(() => StatusText = $"正在连接 {_host.Address}:{_host.Port}…");
            await _session.ConnectAsync(token);
            if (token.IsCancellationRequested) return;
            var shell = await _session.OpenShellAsync(new SshShellRequest { Columns = Engine.Columns, Rows = Engine.Rows }, token);
            _shell = shell;
            IsConnected = true;
            Post(() => StatusText = $"已连接 {_host.User}@{_host.Address}:{_host.Port}");
            _readLoop = Task.Run(() => ReadLoopAsync(shell, token));
        }
        catch (SshHostKeyRejectedException)
        {
            Post(() => StatusText = "已拒绝主机密钥，连接已取消。");
        }
        catch (OperationCanceledException)
        {
            Post(() => StatusText = "连接已取消。");
        }
        catch (SshConnectionException ex)
        {
            Post(() => StatusText = "连接失败：" + ex.Message);
        }
        catch (Exception ex)
        {
            Post(() => StatusText = "连接失败：" + ex.Message);
        }
    }

    private async Task ReadLoopAsync(SshShell shell, CancellationToken cancellationToken)
    {
        var buffer = new byte[8192];
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var read = await shell.ReadAsync(buffer, cancellationToken);
                if (read <= 0) break;
                var chunk = buffer.AsSpan(0, read).ToArray();
                Post(() => FeedAndRedraw(chunk));
            }
            Post(() => StatusText = "SSH 会话已结束。");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!cancellationToken.IsCancellationRequested)
                Post(() => StatusText = "SSH 会话已断开：" + ex.Message);
        }
    }

    public override async Task SendInputAsync(byte[] data)
    {
        var shell = _shell;
        if (shell is null || data.Length == 0) return;
        try { await shell.WriteAsync(data); }
        catch (Exception) { /* shell closed */ }
    }

    public override void Resize(int columns, int rows)
    {
        if (columns < 1 || rows < 1) return;
        Engine.Resize(columns, rows);
        try { _shell?.Resize(columns, rows); } catch (Exception) { }
        NotifyRedraw();
    }

    public override void Close()
    {
        IsConnected = false;
        try { _cts?.Cancel(); } catch (Exception) { }
        try { _shell?.Dispose(); } catch (Exception) { }
        try { _ = _session.DisposeAsync().AsTask(); } catch (Exception) { }
        try { _cts?.Dispose(); } catch (Exception) { }
    }
}
