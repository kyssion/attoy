using Attoy.Protocols.Local;
using Attoy.Terminal;
using CommunityToolkit.Mvvm.ComponentModel;
using TerminalEmulator = Attoy.Terminal.TerminalEmulator;

namespace Attoy.App.ViewModels;

/// <summary>Hosts a local interactive shell on a PTY and feeds its output into the terminal emulator.</summary>
public sealed partial class LocalTerminalViewModel : PageViewModel
{
    private readonly SynchronizationContext? _ui;
    private LocalPtySession? _session;
    private CancellationTokenSource? _cts;
    private Task? _readLoop;

    public LocalTerminalViewModel()
    {
        _ui = SynchronizationContext.Current;
        Engine = new TerminalEmulator(80, 24, 5000);
    }

    public TerminalEmulator Engine { get; }
    public override string Title => "本地终端";
    public override string Subtitle => $"{ShellName} · 本地 PTY（Porta.Pty / ConPTY）";

    [ObservableProperty] private string _statusText = "正在启动本地 Shell…";
    [ObservableProperty] private string _shellName = "本地 Shell";

    /// <summary>Raised on the UI thread after new terminal output has been fed into the emulator.</summary>
    public event Action? RedrawRequested;

    public async Task StartAsync()
    {
        if (_session is not null) return;
        try
        {
            var shells = LocalShellDetector.Detect();
            if (shells.Count == 0)
            {
                Post(() => StatusText = "未检测到可用 Shell（/bin/sh、/bin/bash 等）。");
                return;
            }
            var shell = shells[0];
            var session = await LocalPtySession.StartAsync(new LocalShellOptions
            {
                Shell = shell.Path,
                Args = shell.Args,
                Columns = Engine.Columns,
                Rows = Engine.Rows,
            });
            _session = session;
            Post(() =>
            {
                ShellName = shell.Name;
                OnPropertyChanged(nameof(Subtitle));
                StatusText = $"已启动 {shell.Name}（PID {session.ProcessId}）";
            });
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
                Post(() =>
                {
                    Engine.Feed(chunk);
                    RedrawRequested?.Invoke();
                });
            }
            var exitCode = session.Exited ? session.ExitCode : -1;
            Post(() => StatusText = exitCode >= 0 ? $"Shell 已退出（代码 {exitCode}）。" : "Shell 已结束。");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!cancellationToken.IsCancellationRequested)
                Post(() => StatusText = "本地终端已断开：" + ex.Message);
        }
    }

    public async Task SendInputAsync(byte[] data)
    {
        var session = _session;
        if (session is null || data.Length == 0) return;
        try { await session.WriteAsync(data); }
        catch (Exception) { /* shell exited */ }
    }

    public void Resize(int columns, int rows)
    {
        if (columns < 1 || rows < 1) return;
        Engine.Resize(columns, rows);
        try { _session?.Resize(columns, rows); } catch (Exception) { }
        RedrawRequested?.Invoke();
    }

    public void Close()
    {
        try { _cts?.Cancel(); } catch (Exception) { }
        try { _session?.Kill(); } catch (Exception) { }
        try { _cts?.Dispose(); } catch (Exception) { }
    }

    private void Post(Action action)
    {
        if (_ui is null) action();
        else _ui.Post(_ => action(), null);
    }
}
