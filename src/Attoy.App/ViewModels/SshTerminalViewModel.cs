using System.Diagnostics;
using System.Text;
using Attoy.App.Services;
using Attoy.Core.Hosts;
using Attoy.Protocols.Ssh;

namespace Attoy.App.ViewModels;

/// <summary>Runs an interactive SSH shell through Attoy.Protocols.Ssh and renders it in the terminal engine.</summary>
public sealed class SshTerminalViewModel : TerminalSessionViewModel
{
    private readonly Host _host;
    private SshConnectOptions _options;
    private ShellEncoding _encoding;
    private static readonly object SessionRefSync = new();
    private static readonly Dictionary<ISshSession, int> SessionRefs = new();
    private bool _reuseSession;
    private readonly List<string> _connectionLog = [];
    private readonly List<string> _stageTimings = [];
    private readonly string? _loginPassword;
    private bool _loginPromptAnswered;
    private LoginStepRunner? _loginSteps;
    private Stopwatch? _connectStopwatch;
    private DateTimeOffset _connectedAt;
    private ISshSession _session;
    private SshShell? _shell;
    private SshSftpClient? _sftp;
    private IFileBackend? _fileBackend;
    public bool IsUsingScp { get; private set; }
    public bool IsShellIntegrationActive { get; private set; }
    public string ShellIntegrationProbeResult { get; private set; } = string.Empty;
    private CancellationTokenSource? _cts;
    private Task? _readLoop;
    private Task? _rttLoop;
    private bool _isConnecting;
    private bool _closed;
    private bool _isConnected;
    private bool _hasConnectedOnce;

    public SshTerminalViewModel(Host host, SshConnectOptions options, TerminalPreferences? preferences = null, string? loginPassword = null, ISshSession? sharedSession = null) : base(preferences)
    {
        _host = host;
        _options = options;
        _loginPassword = loginPassword;
        _session = sharedSession ?? new TmdsSshSession(options);
        _reuseSession = sharedSession is not null;
        AddSessionRef(_session);
        _encoding = ShellEncoding.ForName(host.Encoding);
        if (host.AutoLinksOverride is { } autoLinks) Preferences = Preferences with { AutoDetectLinks = autoLinks };
        if (host.SixelEnabledOverride is { } sixel) Preferences = Preferences with { SixelAdvertise = sixel };
        StatusText = Localization.FormatCurrent("ssh.prepare_stage_format", host.Address, host.Port);
    }

    public override string EncodingName => _encoding.Name;
    public override IReadOnlyList<string> SupportedEncodings => ShellEncoding.SupportedNames;

    public override bool SetOutputEncoding(string? name)
    {
        if (!ShellEncoding.TryForName(name, out var encoding)) return false;
        if (string.Equals(_encoding.Name, encoding.Name, StringComparison.OrdinalIgnoreCase)) return true;
        _encoding = encoding;
        OnPropertyChanged(nameof(EncodingName));
        OnPropertyChanged(nameof(Subtitle));
        ReportStage(Localization.FormatCurrent("terminal.encoding_log", encoding.Name));
        return true;
    }

    public string HostId => _host.Id;
    public override string? HostIdForTrigger => _host.Id;
    public override string? HostLabelForAutofill => _host.Label;
    public override string? HostGroupForAutofill => _host.Group;
    public override string? HostUserForAutofill => string.IsNullOrEmpty(_host.User) ? null : _host.User;
    public string HostEnvironmentSignature => string.Join(";", _host.Environment.OrderBy(pair => pair.Key, StringComparer.Ordinal)
        .Select(pair => pair.Key + "=" + pair.Value));
    public string HostLabel => _host.Label;
    public string HostAddress => _host.Address;
    public string HostUser => _host.User;
    public int HostPort => _host.Port;
    public HostProtocol HostProtocol => _host.Protocol;
    public ISshSession Session => _session;
    /// <summary>Optional test hook for RTT probing (defaults to a real SSH exec round-trip).</summary>
    public Func<CancellationToken, Task<int?>>? RttProbe { get; set; }
    protected override bool SupportsPredictiveEcho => true;

    public override string Title => string.IsNullOrWhiteSpace(CustomTitle) ? $"SSH · {_host.Label}" : CustomTitle!;
    public override string Subtitle => $"{_host.User}@{_host.Address}:{_host.Port}" +
        (_reuseSession ? " · " + Localization.TCurrent("ssh.reuse_subtitle") : string.Empty) +
        (_encoding.IsUtf8 ? string.Empty : $" · {_encoding.Name}");

    /// <summary>True after the SSH transport and interactive shell were opened successfully.</summary>
    public bool IsConnected
    {
        get => _isConnected;
        private set
        {
            if (_isConnected == value) return;
            _isConnected = value;
            if (value) _hasConnectedOnce = true;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsDisconnected));
            OnPropertyChanged(nameof(StatusLightBrush));
            OnPropertyChanged(nameof(StatusLightTooltip));
            NotifyConnectionControls();
        }
    }

    public override bool IsDisconnected => !_isConnecting && !IsConnected && _hasConnectedOnce && !_closed;
    public override bool CanReconnect => !_isConnecting && !IsConnected && !_closed;
    public override bool CanCancel => _isConnecting;
    public override bool NeedsCloseConfirmation => IsConnected;
    public override bool CanExportDiagnostics => true;
    public TimeSpan? ConnectionDuration { get; private set; }
    public string HostSummary => $"{_host.Label} ({_host.Id}) {_host.User}@{_host.Address}:{_host.Port}";

    public override TerminalSessionViewModel DuplicateSession()
    {
        SshTerminalViewModel? clone = null;
        var cloneOptions = _options.Copy(stage => clone?.ReportStage(stage));
        var shared = IsConnected && _session.IsConnected ? _session : null;
        clone = new SshTerminalViewModel(_host, cloneOptions, Preferences, _loginPassword, shared);
        return clone;
    }

    private static void AddSessionRef(ISshSession session)
    {
        lock (SessionRefSync)
            SessionRefs[session] = SessionRefs.TryGetValue(session, out var count) ? count + 1 : 1;
    }

    private static async Task ReleaseSessionAsync(ISshSession session, bool dispose)
    {
        var last = false;
        lock (SessionRefSync)
        {
            if (SessionRefs.TryGetValue(session, out var count))
            {
                count--;
                if (count <= 0) { SessionRefs.Remove(session); last = true; }
                else SessionRefs[session] = count;
            }
            else last = true;
        }
        if (last && dispose)
        {
            try { await session.DisposeAsync(); } catch (Exception) { }
        }
    }

    public bool IsReusingConnection => _reuseSession;

    public override string ConnectionLog
    {
        get
        {
            lock (_connectionLog) return string.Join(Environment.NewLine, _connectionLog);
        }
    }

    public string BuildDiagnosticText()
    {
        var sb = new StringBuilder();
        sb.AppendLine("Attoy SSH Diagnostic");
        sb.AppendLine("Version: " + AppVersion.Value);
        sb.AppendLine("Generated: " + DateTimeOffset.Now.ToString("O"));
        sb.AppendLine("Host: " + HostSummary);
        sb.AppendLine("Protocol: " + _host.Protocol);
        sb.AppendLine("AuthMethod: " + _host.AuthMethod);
        sb.AppendLine("Encoding: " + _encoding.Name);
        sb.AppendLine("UseAgent: " + _options.UseAgent);
        sb.AppendLine("UseKerberos: " + _options.UseKerberos);
        sb.AppendLine("IdentitiesOnly: " + _options.IdentitiesOnly);
        sb.AppendLine("AutoReconnect: " + _options.AutoReconnect);
        sb.AppendLine("StartFolder: " + (_host.StartFolder ?? string.Empty));
        sb.AppendLine("LoginCommand: " + (_host.LoginCommand ?? string.Empty));
        sb.AppendLine("LoginSteps: " + (_host.LoginSteps?.Count ?? 0));
        sb.AppendLine("ShellIntegration: " + IsShellIntegrationActive);
        if (!string.IsNullOrEmpty(ShellIntegrationProbeResult)) sb.AppendLine("ShellIntegrationProbe: " + ShellIntegrationProbeResult);
        sb.AppendLine("ProxyCommand: " + (_host.ProxyCommand ?? string.Empty));
        sb.AppendLine("JumpHostId: " + (_host.JumpHostId ?? string.Empty));
        sb.AppendLine("ProxyProfileId: " + (_host.ProxyProfileId ?? string.Empty));
        sb.AppendLine("Connected: " + IsConnected);
        sb.AppendLine("ConnectedAt: " + (_connectedAt == default ? string.Empty : _connectedAt.ToString("O")));
        sb.AppendLine("DurationMs: " + (ConnectionDuration?.TotalMilliseconds ?? 0).ToString("0"));
        sb.AppendLine("--- Stages ---");
        lock (_stageTimings)
            foreach (var item in _stageTimings) sb.AppendLine(item);
        sb.AppendLine("--- Log ---");
        sb.AppendLine(ConnectionLog);
        return sb.ToString();
    }

    public override async Task ExportDiagnosticsAsync(string path)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(path, BuildDiagnosticText(), Encoding.UTF8);
    }

    public override async Task StartAsync()
    {
        if (_shell is not null || _isConnecting) return;
        if (!_reuseSession && _session.IsConnected)
            await ResetSessionAsync();
        _isConnecting = true;
        _loginPromptAnswered = false;
        _loginSteps = _host.LoginSteps is { Count: > 0 } loginSteps
            ? new LoginStepRunner(loginSteps, _loginPassword)
            : null;
        _connectStopwatch = Stopwatch.StartNew();
        lock (_stageTimings) _stageTimings.Clear();
        ConnectionDuration = null;
        NotifyConnectionControls();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        try
        {
            ReportStage(_reuseSession && _session.IsConnected
                ? Localization.FormatCurrent("ssh.reusing_stage_format", _host.Address, _host.Port)
                : Localization.FormatCurrent("ssh.prepare_stage_format", _host.Address, _host.Port));
            if (!_reuseSession || !_session.IsConnected)
                await _session.ConnectAsync(token);
            if (token.IsCancellationRequested) return;
            ReportStage(Localization.TCurrent("i18n.terminal_vm.ssh_stage_opening_shell"));
            var request = new SshShellRequest
            {
                Columns = Engine.Columns,
                Rows = Engine.Rows,
                TerminalType = "xterm-256color",
            };
            IsShellIntegrationActive = false;
            if (Preferences.ShellIntegrationEnabled)
            {
                var posix = await SupportsRemoteIntegrationAsync(token);
                if (posix)
                {
                    request = request with { Command = RemoteShellIntegration.BuildCommand() };
                    IsShellIntegrationActive = true;
                    ReportStage(Localization.TCurrent("i18n.terminal_vm.ssh_stage_enabling_shell_integration"));
                }
                else if (await SupportsRemotePowerShellAsync(token))
                {
                    request = request with { Command = RemoteShellIntegration.BuildPowerShellCommand() };
                    IsShellIntegrationActive = true;
                    ReportStage(Localization.TCurrent("i18n.terminal_vm.ssh_stage_enabling_powershell_integration"));
                }
            }
            SshShell shell;
            try
            {
                shell = await _session.OpenShellAsync(request, token);
            }
            catch (SshConnectionException) when (request.Command is not null && !token.IsCancellationRequested)
            {
                IsShellIntegrationActive = false;
                ReportStage(Localization.TCurrent("i18n.terminal_vm.ssh_stage_integration_fallback"));
                shell = await _session.OpenShellAsync(request with { Command = null }, token);
            }
            _shell = shell;
            IsConnected = true;
            _connectedAt = DateTimeOffset.Now;
            ConnectionDuration = _connectStopwatch?.Elapsed;
            ReportStage(Localization.FormatCurrent("i18n.terminal_vm.ssh_stage_connected_format",
                _host.User, _host.Address, _host.Port, ConnectionDuration?.TotalMilliseconds ?? 0));
            if (!_reuseSession) await SendStartupCommandsAsync(shell, token);
            _readLoop = Task.Run(() => ReadLoopAsync(shell, token), CancellationToken.None);
            _rttLoop = Task.Run(() => RttLoopAsync(token), CancellationToken.None);
        }
        catch (SshHostKeyRejectedException)
        {
            ReportFailure(Localization.TCurrent("i18n.terminal_vm.ssh_error_host_key_rejected"));
            await ResetSessionAsync();
        }
        catch (OperationCanceledException)
        {
            ReportFailure(Localization.TCurrent("i18n.terminal_vm.ssh_error_connect_canceled"));
            await ResetSessionAsync();
        }
        catch (SshConnectionException ex)
        {
            ReportFailure(Localization.FormatCurrent("i18n.terminal_vm.ssh_error_connect_failed_format", ex.Message));
            await ResetSessionAsync();
        }
        catch (Exception ex)
        {
            ReportFailure(Localization.FormatCurrent("i18n.terminal_vm.ssh_error_connect_failed_format", ex.Message));
            await ResetSessionAsync();
        }
        finally
        {
            ConnectionDuration ??= _connectStopwatch?.Elapsed;
            _isConnecting = false;
            NotifyConnectionControls();
        }
    }

    public override void CancelConnect()
    {
        try { _cts?.Cancel(); } catch (Exception) { }
        _ = ReleaseSessionAsync(_session, dispose: true);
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
        if (!IsConnected) throw new InvalidOperationException(Localization.TCurrent("i18n.terminal_vm.ssh_error_not_connected"));
        _sftp = await _session.OpenSftpAsync(cancellationToken);
        return _sftp;
    }

    /// <summary>Resolves the file backend for this session: SFTP, SCP, or automatic SFTP→SCP fallback.</summary>
    public async Task<IFileBackend> GetFileBackendAsync(CancellationToken cancellationToken = default)
    {
        if (_fileBackend is not null) return _fileBackend;
        if (_host.FileProtocol == HostFileProtocol.Scp)
        {
            IsUsingScp = true;
            _fileBackend = new ScpFileBackend(_session);
            return _fileBackend;
        }
        var archiveExecutor = new SshRemoteCommandExecutor(_session);
        if (_host.FileProtocol == HostFileProtocol.Sftp)
        {
            _fileBackend = new SftpFileBackend(await GetSftpAsync(cancellationToken), archiveExecutor);
            return _fileBackend;
        }
        try
        {
            _fileBackend = new SftpFileBackend(await GetSftpAsync(cancellationToken), archiveExecutor);
            return _fileBackend;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AppLog.Info("files", $"SFTP unavailable for {_host.Label}, falling back to SCP: {ex.Message}");
            IsUsingScp = true;
            _fileBackend = new ScpFileBackend(_session);
            return _fileBackend;
        }
    }

    public void ReportStage(string stage)
    {
        var elapsed = _connectStopwatch?.ElapsedMilliseconds ?? 0;
        lock (_connectionLog)
        {
            var line = $"{DateTime.Now:HH:mm:ss.fff} [+{elapsed}ms] {stage}";
            _connectionLog.Add(line);
            if (_connectionLog.Count > 200) _connectionLog.RemoveAt(0);
        }
        lock (_stageTimings)
        {
            _stageTimings.Add($"+{elapsed}ms {stage}");
            if (_stageTimings.Count > 200) _stageTimings.RemoveAt(0);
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

    private async Task<bool> SupportsRemoteIntegrationAsync(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            using var probe = await _session.OpenExecAsync("sh -c 'exit 0'", timeout.Token);
            probe.WriteEof();
            var code = await probe.WaitForExitAsync(timeout.Token);
            ShellIntegrationProbeResult = $"exit {code}";
            return code == 0;
        }
        catch (OperationCanceledException)
        {
            if (cancellationToken.IsCancellationRequested) throw;
            ShellIntegrationProbeResult = "timeout";
            return false;
        }
        catch (Exception ex)
        {
            ShellIntegrationProbeResult = ex.GetType().Name + ": " + ex.Message;
            return false;
        }
    }

    private async Task<bool> SupportsRemotePowerShellAsync(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        foreach (var executable in new[] { "powershell", "pwsh" })
        {
            try
            {
                using var probe = await _session.OpenExecAsync($"{executable} -NoLogo -NoProfile -Command \"exit 0\"", timeout.Token);
                probe.WriteEof();
                var code = await probe.WaitForExitAsync(timeout.Token);
                if (code == 0)
                {
                    ShellIntegrationProbeResult = $"{executable} exit 0";
                    return true;
                }
            }
            catch (OperationCanceledException)
            {
                if (cancellationToken.IsCancellationRequested) throw;
            }
            catch (Exception) { }
        }
        return false;
    }

    private async Task ResetSessionAsync()
    {
        try { _cts?.Cancel(); } catch (Exception) { }
        var shell = _shell;
        _shell = null;
        _sftp = null;
        _fileBackend = null;
        IsUsingScp = false;
        IsShellIntegrationActive = false;
        IsConnected = false;
        if (shell is not null)
        {
            try { shell.Dispose(); } catch (Exception) { }
        }
        await ReleaseSessionAsync(_session, dispose: true);
        _session = new TmdsSshSession(_options);
        _reuseSession = false;
        AddSessionRef(_session);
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
                var text = Encoding.UTF8.GetString(chunk);
                if (_loginSteps is not null)
                {
                    if (_loginSteps.Feed(text) is { } stepAction) ApplyLoginStep(shell, stepAction);
                }
                else
                {
                    MaybeAnswerLoginPrompt(shell, text);
                }
                Post(() => FeedAndRedraw(chunk));
            }
            if (ReferenceEquals(_shell, shell))
            {
                _shell = null;
                IsConnected = false;
                if (ShouldAutoReconnect())
                {
                    ReportStage(Localization.TCurrent("i18n.terminal_vm.ssh_stage_ended_auto_reconnecting"));
                    _ = AutoReconnectAsync();
                }
                else
                {
                    ReportStage(Localization.TCurrent("i18n.terminal_vm.ssh_stage_ended"));
                    if (!_closed) NotifySessionEnded(0, Localization.TCurrent("i18n.terminal_vm.ssh_end_reason_shell_exit"));
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!cancellationToken.IsCancellationRequested && ReferenceEquals(_shell, shell))
            {
                _shell = null;
                IsConnected = false;
                if (ShouldAutoReconnect())
                {
                    ReportFailure(Localization.FormatCurrent("i18n.terminal_vm.ssh_error_disconnected_reconnecting_format", ex.Message));
                    _ = AutoReconnectAsync();
                }
                else
                {
                    ReportFailure(Localization.FormatCurrent("i18n.terminal_vm.ssh_error_disconnected_format", ex.Message));
                    if (!_closed) NotifySessionEnded(null, Localization.TCurrent("i18n.terminal_vm.ssh_end_reason_abnormal_disconnect"));
                }
            }
        }
        finally
        {
            if (ReferenceEquals(_shell, shell)) _shell = null;
            NotifyConnectionControls();
        }
    }

    private void MaybeAnswerLoginPrompt(SshShell shell, string text)
    {
        if (string.IsNullOrEmpty(_loginPassword) || _loginPromptAnswered) return;
        if (!LoginPromptHelper.IsLoginPrompt(text)) return;
        _loginPromptAnswered = true;
        try
        {
            var payload = _encoding.EncodeText(_loginPassword + "\r");
            _ = shell.WriteAsync(payload, CancellationToken.None).AsTask();
            ReportStage(Localization.TCurrent("i18n.terminal_vm.ssh_stage_post_login_auto_answered"));
        }
        catch (Exception) { }
    }

    private void ApplyLoginStep(SshShell shell, LoginStepAction action)
    {
        if (!action.HasSend)
        {
            ReportStage(action.Message);
            return;
        }
        try
        {
            var payload = _encoding.EncodeText(action.Send + "\r");
            _ = shell.WriteAsync(payload, CancellationToken.None).AsTask();
            ReportStage(action.Message);
        }
        catch (Exception ex)
        {
            ReportStage(Localization.FormatCurrent("i18n.terminal_vm.ssh_error_login_step_answer_failed_format", ex.Message));
        }
    }

    private bool ShouldAutoReconnect() => !_closed && !_isConnecting && _options.AutoReconnect;

    private async Task AutoReconnectAsync()
    {
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            try { await Task.Delay(TimeSpan.FromMilliseconds(250 * attempt)); }
            catch (Exception) { return; }
            if (_closed || _isConnecting || _shell is not null) return;
            ReportStage(Localization.FormatCurrent("i18n.terminal_vm.ssh_stage_auto_reconnect_attempt_format", attempt));
            await StartAsync();
            if (IsConnected)
            {
                ReportStage(Localization.TCurrent("i18n.terminal_vm.ssh_stage_auto_reconnect_success"));
                return;
            }
        }
    }

    private async Task RttLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(2000, cancellationToken);
            while (!cancellationToken.IsCancellationRequested && IsConnected)
            {
                await ProbeNetworkRttAsync(cancellationToken);
                await Task.Delay(15000, cancellationToken);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AppLog.Info("ssh", $"RTT probe loop stopped: {ex.GetType().Name}");
        }
    }

    public async Task<int?> ProbeNetworkRttAsync(CancellationToken cancellationToken = default)
    {
        if (IsDisposedOrClosed()) return null;
        try
        {
            int? measured;
            if (RttProbe is { } probe)
            {
                measured = await probe(cancellationToken);
            }
            else
            {
                if (!IsConnected) return null;
                var stopwatch = Stopwatch.StartNew();
                using var process = await _session.OpenExecAsync("true", cancellationToken);
                process.WriteEof();
                var reader = new StreamReader(process.StandardOutput, Encoding.UTF8);
                _ = await reader.ReadToEndAsync(cancellationToken);
                var exit = await process.WaitForExitAsync(cancellationToken);
                measured = exit == 0 ? (int)stopwatch.ElapsedMilliseconds : null;
            }
            if (measured is { } value) Post(() => SetNetworkRtt(value));
            return measured;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception)
        {
            return null;
        }
    }

    private bool IsDisposedOrClosed() => _closed;

    public override async Task SendInputAsync(byte[] data)
    {
        var shell = _shell;
        if (shell is null || data.Length == 0) return;
        TrackInput(data);
        NoteInputSent();
        try { await shell.WriteAsync(_encoding.FromEmulator(data)); }
        catch (Exception) { /* shell closed */ }
    }

    public override void Resize(int columns, int rows)
    {
        if (columns < 1 || rows < 1) return;
        Engine.Resize(columns, rows);
        RecordResize(columns, rows);
        try { _shell?.Resize(columns, rows); } catch (Exception) { }
        NotifyRedraw();
    }

    public override void Close()
    {
        StopOutputLogging();
        StopRecording();
        _closed = true;
        _isConnecting = false;
        IsConnected = false;
        try { _cts?.Cancel(); } catch (Exception) { }
        try { _shell?.Dispose(); } catch (Exception) { }
        _shell = null;
        _sftp = null;
        _fileBackend = null;
        IsUsingScp = false;
        IsShellIntegrationActive = false;
        _ = ReleaseSessionAsync(_session, dispose: true);
        try { _cts?.Dispose(); } catch (Exception) { }
        NotifyConnectionControls();
    }
}
