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
        StatusText = IsSensitive
            ? Localization.TCurrent("i18n.terminal_vm.local_status_starting_login")
            : Localization.TCurrent("i18n.terminal_vm.local_status_starting_shell");
    }

    public override bool IsSensitive => _launch?.Sensitive == true;
    public override string Title => string.IsNullOrWhiteSpace(CustomTitle)
        ? IsSensitive
            ? Localization.TCurrent("i18n.terminal_vm.local_title_cli_login_terminal")
            : Localization.TCurrent("i18n.terminal_vm.local_title_terminal")
        : CustomTitle!;
    public override string Subtitle => IsSensitive
        ? Localization.FormatCurrent("i18n.terminal_vm.local_subtitle_sensitive_format", ShellName)
        : Localization.FormatCurrent("i18n.terminal_vm.local_subtitle_format", ShellName);

    [ObservableProperty] private string _shellName = Localization.TCurrent("i18n.terminal_vm.local_shell_name_default");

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
                    Post(() => StatusText = Localization.FormatCurrent("i18n.terminal_vm.local_error_login_program_missing_format", loginProgram));
                    return;
                }
                shell = new LocalShellInfo("cli-login", Localization.TCurrent("i18n.terminal_vm.local_shell_name_cli_login"), loginProgram, _launch.LoginArgs?.ToList() ?? []);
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
                    shell = new LocalShellInfo("custom", Localization.TCurrent("i18n.terminal_vm.local_shell_name_custom"), customPath, ShellArguments.Split(Preferences.LocalShellArgs));
                    args = shell.Args;
                }
                else
                {
                    if (shells.Count == 0)
                    {
                        Post(() => StatusText = Localization.TCurrent("i18n.terminal_vm.local_error_no_shell"));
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
                    ? Localization.FormatCurrent("i18n.terminal_vm.local_status_started_sensitive_format", shell.Name, session.ProcessId)
                    : Localization.FormatCurrent("i18n.terminal_vm.local_status_started_format", shell.Name, session.ProcessId);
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
            Post(() => StatusText = Localization.FormatCurrent("i18n.terminal_vm.local_error_start_failed_format", ex.Message));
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
                StatusText = exitCode >= 0
                    ? Localization.FormatCurrent("i18n.terminal_vm.local_status_shell_exited_format", exitCode)
                    : Localization.TCurrent("i18n.terminal_vm.local_status_shell_ended");
                NotifySessionEnded(exitCode >= 0 ? exitCode : null, exitCode >= 0
                    ? Localization.TCurrent("i18n.terminal_vm.local_end_reason_shell_exit")
                    : Localization.TCurrent("i18n.terminal_vm.local_end_reason_shell_abnormal_exit"));
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!cancellationToken.IsCancellationRequested)
                Post(() =>
                {
                    StatusText = Localization.FormatCurrent("i18n.terminal_vm.local_error_disconnected_format", ex.Message);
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
