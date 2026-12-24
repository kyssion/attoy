using Attoy.App.Services;
using Attoy.Core.Hosts;
using Attoy.Protocols.Ssh;

namespace Attoy.App.ViewModels;

/// <summary>Runs an interactive SSH shell through Attoy.Protocols.Ssh and renders it in the terminal engine.</summary>
public sealed class SshTerminalViewModel : TerminalSessionViewModel
{
    private readonly Host _host;
    private SshConnectOptions _options;
    private readonly ShellEncoding _encoding;
    private readonly List<string> _connectionLog = [];
    private TmdsSshSession _session;
    private SshShell? _shell;
    private SshSftpClient? _sftp;
    private CancellationTokenSource? _cts;
    private Task? _readLoop;
    private bool _isConnecting;
    private bool _closed;
    private bool _isConnected;

    public SshTerminalViewModel(Host host, SshConnectOptions options, TerminalPreferences? preferences = null) : base(preferences)
    {
        _host = host;
        _options = options;
        _session = new TmdsSshSession(options);
        _encoding = ShellEncoding.ForName(host.Encoding);
        StatusText = $"正在准备连接 {host.Address}:{host.Port}…";
    }

    public string HostId => _host.Id;
    public ISshSession Session => _session;
    public override string Title => string.IsNullOrWhiteSpace(CustomTitle) ? $"SSH · {_host.Label}" : CustomTitle!;
    public override string Subtitle => $"{_host.User}@{_host.Address}:{_host.Port}" +
        (_encoding.IsUtf8 ? string.Empty : $" · {_encoding.Name}");

    /// <summary>True after the SSH transport and interactive shell were opened successfully.</summary>
    public bool IsConnected
    {
        get => _isConnected;
        private set
        {
            if (_isConnected == value) return;
            _isConnected = value;
            OnPropertyChanged();
            NotifyConnectionControls();
        }
    }

    public override bool CanReconnect => !_isConnecting && !IsConnected && !_closed;
    public override bool CanCancel => _isConnecting;
    public override bool NeedsCloseConfirmation => IsConnected;

    public override TerminalSessionViewModel DuplicateSession()
    {
        SshTerminalViewModel? clone = null;
        var cloneOptions = _options.Copy(stage => clone?.ReportStage(stage));
        clone = new SshTerminalViewModel(_host, cloneOptions, Preferences);
        return clone;
    }

    public override string ConnectionLog
    {
        get
        {
            lock (_connectionLog) return string.Join(Environment.NewLine, _connectionLog);
        }
    }

    public override async Task StartAsync()
    {
        if (_shell is not null || _isConnecting) return;
        if (_session.IsConnected)
            await ResetSessionAsync();
        _isConnecting = true;
        NotifyConnectionControls();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        try
        {
            ReportStage($"正在准备连接 {_host.Address}:{_host.Port}…");
            await _session.ConnectAsync(token);
            if (token.IsCancellationRequested) return;
            ReportStage("正在打开 Shell…");
            var shell = await _session.OpenShellAsync(new SshShellRequest
            {
                Columns = Engine.Columns,
                Rows = Engine.Rows,
                TerminalType = "xterm-256color",
            }, token);
            _shell = shell;
            IsConnected = true;
            ReportStage($"已连接 {_host.User}@{_host.Address}:{_host.Port}");
            await SendStartupCommandsAsync(shell, token);
            _readLoop = Task.Run(() => ReadLoopAsync(shell, token), CancellationToken.None);
        }
        catch (SshHostKeyRejectedException)
        {
            ReportFailure("已拒绝主机密钥，连接已取消。");
            await ResetSessionAsync();
        }
        catch (OperationCanceledException)
        {
            ReportFailure("连接已取消。");
            await ResetSessionAsync();
        }
        catch (SshConnectionException ex)
        {
            ReportFailure("连接失败：" + ex.Message);
            await ResetSessionAsync();
        }
        catch (Exception ex)
        {
            ReportFailure("连接失败：" + ex.Message);
            await ResetSessionAsync();
        }
        finally
        {
            _isConnecting = false;
            NotifyConnectionControls();
        }
    }

    public override void CancelConnect()
    {
        try { _cts?.Cancel(); } catch (Exception) { }
        _ = _session.DisposeAsync().AsTask();
    }

    public override async Task ReconnectAsync()
    {
        if (_isConnecting) return;
        _closed = false;
        await ResetSessionAsync();
        await StartAsync();
    }

    /// <summary>Opens (and caches) an SFTP client on this connected SSH session.</summary>
    public async Task<SshSftpClient> GetSftpAsync(CancellationToken cancellationToken = default)
    {
        if (_sftp is not null) return _sftp;
        if (!IsConnected) throw new InvalidOperationException("SSH 会话尚未连接");
        _sftp = await _session.OpenSftpAsync(cancellationToken);
        return _sftp;
    }

    public void ReportStage(string stage)
    {
        lock (_connectionLog)
        {
            _connectionLog.Add($"{DateTime.Now:HH:mm:ss} {stage}");
            if (_connectionLog.Count > 200) _connectionLog.RemoveAt(0);
        }
        Post(() =>
        {
            StatusText = stage;
            OnPropertyChanged(nameof(ConnectionLog));
        });
    }

    private void ReportFailure(string message)
    {
        lock (_connectionLog)
        {
            _connectionLog.Add($"{DateTime.Now:HH:mm:ss} {message}");
            if (_connectionLog.Count > 200) _connectionLog.RemoveAt(0);
        }
        Post(() =>
        {
            StatusText = message;
            OnPropertyChanged(nameof(ConnectionLog));
        });
    }

    private async Task ResetSessionAsync()
    {
        try { _cts?.Cancel(); } catch (Exception) { }
        var shell = _shell;
        _shell = null;
        _sftp = null;
        IsConnected = false;
        if (shell is not null)
        {
            try { shell.Dispose(); } catch (Exception) { }
        }
        try { await _session.DisposeAsync(); } catch (Exception) { }
        _session = new TmdsSshSession(_options);
        try { _cts?.Dispose(); } catch (Exception) { }
        _cts = null;
        _readLoop = null;
        NotifyConnectionControls();
    }

    private async Task SendStartupCommandsAsync(SshShell shell, CancellationToken cancellationToken)
    {
        foreach (var command in BuildStartupCommands(_host))
        {
            if (cancellationToken.IsCancellationRequested) return;
            var bytes = _encoding.EncodeText(command + "\r");
            await shell.WriteAsync(bytes, cancellationToken);
        }
    }

    /// <summary>
    /// Commands typed after the login shell starts: optional directory change followed by the
    /// configured login command. Paths are POSIX single-quoted so no shell metacharacters run.
    /// </summary>
    public static IReadOnlyList<string> BuildStartupCommands(Host host)
    {
        var commands = new List<string>(2);
        if (!string.IsNullOrWhiteSpace(host.StartFolder))
            commands.Add($"cd -- {PosixQuote(host.StartFolder.Trim())}");
        if (!string.IsNullOrWhiteSpace(host.LoginCommand))
            commands.Add(host.LoginCommand.Trim());
        return commands;
    }

    public static string PosixQuote(string value) => "'" + value.Replace("'", "'\\''") + "'";

    private async Task ReadLoopAsync(SshShell shell, CancellationToken cancellationToken)
    {
        var buffer = new byte[8192];
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var read = await shell.ReadAsync(buffer, cancellationToken);
                if (read <= 0) break;
                var chunk = _encoding.ToEmulator(buffer.AsSpan(0, read));
                Post(() => FeedAndRedraw(chunk));
            }
            if (ReferenceEquals(_shell, shell))
            {
                var wasConnected = IsConnected;
                _shell = null;
                IsConnected = false;
                ReportStage(wasConnected ? "SSH 会话已结束。" : "SSH 会话已断开。");
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!cancellationToken.IsCancellationRequested && ReferenceEquals(_shell, shell))
            {
                _shell = null;
                IsConnected = false;
                ReportFailure("SSH 会话已断开：" + ex.Message);
            }
        }
        finally
        {
            if (ReferenceEquals(_shell, shell)) _shell = null;
            NotifyConnectionControls();
        }
    }

    public override async Task SendInputAsync(byte[] data)
    {
        var shell = _shell;
        if (shell is null || data.Length == 0) return;
        try { await shell.WriteAsync(_encoding.FromEmulator(data)); }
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
        _closed = true;
        _isConnecting = false;
        IsConnected = false;
        try { _cts?.Cancel(); } catch (Exception) { }
        try { _shell?.Dispose(); } catch (Exception) { }
        _shell = null;
        _sftp = null;
        try { _ = _session.DisposeAsync().AsTask(); } catch (Exception) { }
        try { _cts?.Dispose(); } catch (Exception) { }
        NotifyConnectionControls();
    }
}
