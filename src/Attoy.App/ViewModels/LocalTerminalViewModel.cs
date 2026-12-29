using Attoy.App.Services;
using Attoy.Protocols.Local;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Attoy.App.ViewModels;

/// <summary>Hosts a local interactive shell on a PTY and feeds its output into the terminal emulator.</summary>
public sealed partial class LocalTerminalViewModel : TerminalSessionViewModel
{
    private LocalPtySession? _session;
    private CancellationTokenSource? _cts;
    private Task? _readLoop;
    private ShellIntegrationSetup? _shellIntegration;
    private readonly AppLaunchOptions? _launch;
    private string? _loginTempDirectory;

    public LocalTerminalViewModel(TerminalPreferences? preferences = null, AppLaunchOptions? launch = null) : base(preferences)
    {
        _launch = launch;
        StatusText = IsSensitive ? "正在启动 CLI 登录终端…" : "正在启动本地 Shell…";
    }

    public override bool IsSensitive => _launch?.Sensitive == true;
    public override string Title => string.IsNullOrWhiteSpace(CustomTitle)
        ? IsSensitive ? "CLI 登录终端" : "本地终端"
        : CustomTitle!;
    public override string Subtitle => IsSensitive
        ? $"{ShellName} · 敏感登录终端（不入日志/AI上下文/录制）"
        : $"{ShellName} · 本地 PTY（Porta.Pty / ConPTY）";

    [ObservableProperty] private string _shellName = "本地 Shell";

    public override TerminalSessionViewModel? DuplicateSession() =>
        IsSensitive
            ? null
            : new LocalTerminalViewModel(Preferences, _launch is null ? null : _launch with { Command = null });

    public AppLaunchOptions? LaunchOptions => _launch;

    public override async Task StartAsync()
    {
        if (_session is not null) return;
        try
        {
            LocalShellInfo shell;
            IReadOnlyList<string> args;
            string? workingDirectory = _launch?.Directory;
            if (!string.IsNullOrWhiteSpace(_launch?.LoginProgram))
            {
                var loginProgram = _launch!.LoginProgram!;
                if (!File.Exists(loginProgram))
                {
                    Post(() => StatusText = "CLI 登录程序不存在：" + loginProgram);
                    return;
                }
                shell = new LocalShellInfo("cli-login", "CLI 登录", loginProgram, _launch.LoginArgs?.ToList() ?? []);
                args = shell.Args;
                _loginTempDirectory = Path.Combine(Path.GetTempPath(), "attoy-cli-login-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(_loginTempDirectory);
                workingDirectory = _loginTempDirectory;
            }
            else
            {
                var shells = LocalShellDetector.Detect();
                var customPath = Preferences.LocalShellPath;
                if (!string.IsNullOrWhiteSpace(customPath) && File.Exists(customPath))
                {
                    shell = new LocalShellInfo("custom", "自定义 Shell", customPath, ShellArguments.Split(Preferences.LocalShellArgs));
                    args = shell.Args;
                }
                else
                {
                    if (shells.Count == 0)
                    {
                        Post(() => StatusText = "未检测到可用 Shell（/bin/sh、/bin/bash 等）。");
                        return;
                    }
                    shell = shells[0];
                    if (!string.IsNullOrWhiteSpace(_launch?.LocalShell))
                    {
                        var requested = _launch!.LocalShell!;
                        var match = shells.FirstOrDefault(candidate =>
                            candidate.Id.Equals(requested, StringComparison.OrdinalIgnoreCase) ||
                            candidate.Name.Equals(requested, StringComparison.OrdinalIgnoreCase) ||
                            candidate.Path.Equals(requested, StringComparison.OrdinalIgnoreCase));
                        if (match is not null) shell = match;
                    }
                    args = shell.Args;
                }
            }
            var env = new Dictionary<string, string>(ShellEnvironment.Parse(Preferences.LocalShellEnv), StringComparer.Ordinal);
            if (string.IsNullOrWhiteSpace(_launch?.LoginProgram))
            {
                if (WslPathMapper.IsWslShell(shell.Path, shell.Id) && !string.IsNullOrWhiteSpace(workingDirectory))
                {
                    var mapped = WslPathMapper.ToWslPath(workingDirectory!);
                    if (mapped.StartsWith('/')) args = WslPathMapper.ApplyCd(args, mapped);
                }
                if (Preferences.ShellIntegrationEnabled &&
                    ShellIntegrationSetup.TryApply(shell, args, env, out var integratedShell, out var integratedArgs, out var integration))
                {
                    shell = integratedShell;
                    args = integratedArgs;
                    _shellIntegration = integration;
                }
            }
            var session = await LocalPtySession.StartAsync(new LocalShellOptions
            {
                Shell = shell.Path,
                Args = args,
                WorkingDirectory = workingDirectory,
                Environment = env.Count > 0 ? env : null,
                Columns = Engine.Columns,
                Rows = Engine.Rows,
            });
            _session = session;
            Post(() =>
            {
                ShellName = shell.Name;
                OnPropertyChanged(nameof(Subtitle));
                StatusText = IsSensitive
                    ? $"已启动 {shell.Name}（PID {session.ProcessId}）；敏感登录终端不记录日志/AI上下文/录制"
                    : $"已启动 {shell.Name}（PID {session.ProcessId}）";
            });
            if (string.IsNullOrWhiteSpace(_launch?.LoginProgram) && !string.IsNullOrWhiteSpace(_launch?.Command))
            {
                try { await session.WriteAsync(System.Text.Encoding.UTF8.GetBytes(_launch!.Command + "\r")); }
                catch (Exception) { }
            }
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            _readLoop = Task.Run(() => ReadLoopAsync(session, token));
        }
        catch (Exception ex)
        {
            Post(() => StatusText = "启动本地终端失败：" + ex.Message);
        }
    }

    private async Task ReadLoopAsync(LocalPtySession session, CancellationToken cancellationToken)
    {
        var buffer = new byte[8192];
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var read = await session.ReadAsync(buffer, cancellationToken);
                if (read <= 0) break;
                var chunk = buffer.AsSpan(0, read).ToArray();
                Post(() => FeedAndRedraw(chunk));
            }
            var exitCode = session.Exited ? session.ExitCode : -1;
            Post(() =>
            {
                StatusText = exitCode >= 0 ? $"Shell 已退出（代码 {exitCode}）。" : "Shell 已结束。";
                NotifySessionEnded(exitCode >= 0 ? exitCode : null, exitCode >= 0 ? "本地 Shell 退出" : "本地 Shell 异常退出");
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!cancellationToken.IsCancellationRequested)
                Post(() =>
                {
                    StatusText = "本地终端已断开：" + ex.Message;
                    NotifySessionEnded(null);
                });
        }
    }

    public override async Task SendInputAsync(byte[] data)
    {
        var session = _session;
        if (session is null || data.Length == 0) return;
        TrackInput(data);
        NoteInputSent();
        try { await session.WriteAsync(data); }
        catch (Exception) { /* shell exited */ }
    }

    public override void Resize(int columns, int rows)
    {
        if (columns < 1 || rows < 1) return;
        Engine.Resize(columns, rows);
        RecordResize(columns, rows);
        try { _session?.Resize(columns, rows); } catch (Exception) { }
        NotifyRedraw();
    }

    public override void Close()
    {
        StopOutputLogging();
        StopRecording();
        try { _cts?.Cancel(); } catch (Exception) { }
        try { _session?.Kill(); } catch (Exception) { }
        try { _cts?.Dispose(); } catch (Exception) { }
        try { _shellIntegration?.Dispose(); } catch (Exception) { }
        _shellIntegration = null;
        if (_loginTempDirectory is not null)
        {
            var directory = _loginTempDirectory;
            _loginTempDirectory = null;
            try { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); } catch (Exception) { }
        }
    }
}
