using System.Text;
using Attoy.App.Services;
using Attoy.App.Views;
using Attoy.Core.History;
using Attoy.Core.Identities;
using Attoy.Core.Snippets;
using Attoy.Terminal;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Threading;

namespace Attoy.App.ViewModels;

/// <summary>Terminal-centric actions exposed by the main window: snippets, autofill, logging, recording, history and replay.</summary>
internal sealed class MainWindowTerminalActionCoordinator
{
    private readonly AppServices _services;
    private readonly TerminalWorkspaceViewModel _workspace;
    private readonly Func<Window?> _window;
    private readonly IDialogService _dialogs;
    private readonly Action<string, string> _showToast;
    private readonly Action<string> _showStatus;
    private readonly Func<string, bool, bool> _readSettingBool;
    private readonly Action<string> _setLastNotification;
    private readonly Action<string, string, TerminalSessionViewModel?> _notifyWithFocus;

    public MainWindowTerminalActionCoordinator(
        AppServices services,
        TerminalWorkspaceViewModel workspace,
        Func<Window?> window,
        IDialogService dialogs,
        Action<string, string> showToast,
        Action<string> showStatus,
        Func<string, bool, bool> readSettingBool,
        Action<string> setLastNotification,
        Action<string, string, TerminalSessionViewModel?> notifyWithFocus)
    {
        _services = services;
        _workspace = workspace;
        _window = window;
        _dialogs = dialogs;
        _showToast = showToast;
        _showStatus = showStatus;
        _readSettingBool = readSettingBool;
        _setLastNotification = setLastNotification;
        _notifyWithFocus = notifyWithFocus;
    }

    public async Task SendSnippetAsync(Snippet snippet)
    {
        var targets = _workspace.BroadcastTargets.Count > 0
            ? _workspace.BroadcastTargets.ToList()
            : _workspace.SelectedSession is { } single ? [single] : [];
        if (targets.Count == 0)
        {
            _showToast(Localization.TCurrent("main.snippet.no_terminal"), Localization.TCurrent("main.snippet.no_terminal_body"));
            return;
        }
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var variable in SnippetTemplate.ExtractVariables(snippet.Command))
        {
            string? value = variable.DefaultValue;
            if (_window() is not null)
                value = await _dialogs.PromptTextAsync($"{snippet.Name} · {variable.Name}", variable.DefaultValue);
            if (value is null) return;
            values[variable.Name] = value;
        }
        var resolved = SnippetTemplate.Resolve(snippet.Command, values);
        var payload = resolved.Replace("\r\n", "\r").Replace("\n", "\r");
        if (snippet.SendEnter) payload += "\r";
        try
        {
            foreach (var target in targets)
                await target.SendInputAsync(Encoding.UTF8.GetBytes(payload));
            AppLog.Info("snippet", $"sent snippet {snippet.Name} to {targets.Count} target(s)");
            _showStatus(targets.Count > 1
                ? Localization.FormatCurrent("main.snippet.sent_multi_format", targets.Count, snippet.Name)
                : Localization.FormatCurrent("main.snippet.sent_format", snippet.Name));
            if (snippet.Background)
            {
                _showToast(Localization.TCurrent("main.snippet.background"), Localization.FormatCurrent("main.snippet.background_body_format", snippet.Name, targets.Count));
                TrackBackgroundSnippet(snippet.Name, targets);
            }
        }
        catch (Exception ex)
        {
            AppLog.RecordException("snippet", ex);
            _showToast(Localization.TCurrent("main.snippet.send_failed"), ex.Message);
        }
    }

    private void TrackBackgroundSnippet(string name, IReadOnlyList<TerminalSessionViewModel> targets)
    {
        var pending = targets.Count;
        var completed = 0;
        var finished = false;
        var gate = new object();
        void Cleanup()
        {
            foreach (var target in targets) target.CommandCompleted -= Handler;
        }
        void Handler(int? exitCode)
        {
            lock (gate)
            {
                if (finished) return;
                completed++;
                if (completed < pending) return;
                finished = true;
            }
            Cleanup();
            Dispatcher.UIThread.Post(() =>
                _showToast(Localization.FormatCurrent("main.snippet.completed_title_format", name),
                    exitCode is > 0 ? Localization.FormatCurrent("main.snippet.exit_code_failed_format", exitCode) : Localization.TCurrent("main.snippet.completed_ok")));
        }
        foreach (var target in targets)
            target.CommandCompleted += Handler;
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromMinutes(10));
            bool timedOut;
            lock (gate)
            {
                timedOut = !finished;
                if (timedOut) finished = true;
            }
            if (!timedOut) return;
            Cleanup();
            Dispatcher.UIThread.Post(() =>
                _showToast(Localization.FormatCurrent("main.snippet.timeout_title_format", name), Localization.TCurrent("main.snippet.timeout_body")));
        });
    }

    public void ToggleOutputLogging()
    {
        var session = _workspace.SelectedSession;
        if (session is null) { _showToast(Localization.TCurrent("main.output_log.title"), Localization.TCurrent("main.output_log.no_terminal")); return; }
        if (session.IsSensitive) { _showToast(Localization.TCurrent("main.output_log.title"), Localization.TCurrent("main.output_log.sensitive")); return; }
        if (session.IsOutputLogging)
        {
            var previous = session.OutputLogPath;
            session.StopOutputLogging();
            AppLog.Info("output-log", $"stopped {previous}");
            _showStatus(Localization.FormatCurrent("main.output_log.stopped_format", previous));
            return;
        }
        try
        {
            var path = StartOutputLoggingForSession(session);
            _showStatus(Localization.FormatCurrent("main.output_log.recording_format", path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _showToast(Localization.TCurrent("main.output_log.start_failed"), ex.Message);
        }
    }

    private string StartOutputLoggingForSession(TerminalSessionViewModel session)
    {
        var settings = _services.Settings;
        var directory = OutputLogFilePlanner.ResolveDirectory(
            _services.DataDirectory, settings.GetString("output_log_directory"));
        var path = OutputLogFilePlanner.NextPath(directory, DateTimeOffset.Now);
        var maxBytes = Math.Clamp(settings.GetInt("output_log_max_mb"), 1, 1024) * 1024L * 1024L;
        var timestamp = settings.GetBool("output_log_timestamp");
        var keepFiles = Math.Clamp(settings.GetInt("output_log_keep_files"), 1, 32);
        session.StartOutputLogging(path, maxBytes, timestamp, keepFiles);
        AppLog.Info("output-log", $"started {path}");
        return path;
    }

    public void TryStartAutoOutputLogging(TerminalSessionViewModel session)
    {
        if (session.IsSensitive) return;
        try
        {
            if (!_services.Settings.GetBool("output_log_auto")) return;
            StartOutputLoggingForSession(session);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or Attoy.Core.Settings.SettingException)
        {
            AppLog.RecordException("output-log", ex, "auto start failed");
        }
    }

    public IReadOnlyList<AutofillCandidate> ResolveAutofillCandidates(TerminalSessionViewModel session, string promptText)
    {
        var input = new AutofillMatchInput(promptText, session.HostLabelForAutofill, session.HostGroupForAutofill, session.HostUserForAutofill);
        return AutofillResolver.Resolve(_services.AutofillRules, _services.Identities, _services.Vault, input);
    }

    public async Task OnPasswordPromptDetectedAsync(TerminalSessionViewModel session, string promptText)
    {
        try
        {
            var windowActive = false;
            if (Dispatcher.UIThread.CheckAccess())
                windowActive = _window() is { IsActive: true };
            if (!windowActive && _readSettingBool("notifications_enabled", true))
            {
                _setLastNotification(Localization.TCurrent("main.notify.waiting_password"));
                _notifyWithFocus(Localization.TCurrent("main.notify.waiting_password_title"), Localization.TCurrent("main.notify.waiting_password_body"), session);
            }
            var candidates = ResolveAutofillCandidates(session, promptText);
            if (candidates.Count == 0) return;
            var auto = candidates.FirstOrDefault(c => c.Rule is { SendWithoutConfirm: true });
            if (auto is not null)
            {
                await session.SendInputAsync(Encoding.UTF8.GetBytes(auto.Value + "\r"));
                AppLog.Info("autofill", $"sent {auto.Label} without confirmation");
                _showStatus(Localization.FormatCurrent("main.autofill.auto_format", auto.Label));
                return;
            }
            var owner = _window();
            if (owner is null) return;
            var dialog = new AutofillPromptWindow(promptText, candidates);
            var selected = await dialog.ShowDialog<AutofillCandidate?>(owner);
            if (selected is null) return;
            await session.SendInputAsync(Encoding.UTF8.GetBytes(selected.Value + "\r"));
            AppLog.Info("autofill", $"sent {selected.Label}");
            _showStatus(Localization.FormatCurrent("main.autofill.filled_format", selected.Label));
        }
        catch (Exception ex)
        {
            AppLog.RecordException("autofill", ex);
        }
    }

    public async Task ChooseBroadcastTargetsAsync()
    {
        var owner = _window();
        if (owner is null) return;
        var dialog = new BroadcastTargetsWindow(_workspace.Tabs, _workspace.BroadcastTargets);
        var selected = await dialog.ShowDialog<IReadOnlyList<TerminalSessionViewModel>?>(owner);
        if (selected is null) return;
        if (selected.Count == 0)
        {
            _workspace.ClearBroadcastTargets();
            _showStatus(Localization.TCurrent("main.broadcast.all_panes"));
        }
        else
        {
            _workspace.SetBroadcastTargets(selected);
            _showStatus(Localization.FormatCurrent("main.broadcast.selected_format", selected.Count));
        }
    }

    public void OpenCommandHistory()
    {
        var owner = _window();
        if (owner is null) return;
        var window = new CommandHistoryWindow(_services.CommandHistory, (command, withEnter) => _ = SendHistoryCommandAsync(command, withEnter));
        _ = window.ShowDialog(owner);
    }

    private async Task SendHistoryCommandAsync(string command, bool withEnter)
    {
        var session = _workspace.SelectedSession;
        if (session is null) { _showToast(Localization.TCurrent("main.history.title"), Localization.TCurrent("main.history.no_terminal")); return; }
        var payload = "\u0015" + command + (withEnter ? "\r" : string.Empty);
        try
        {
            await session.SendInputAsync(Encoding.UTF8.GetBytes(payload));
            _showStatus(withEnter ? Localization.FormatCurrent("main.history.sent_format", command) : Localization.FormatCurrent("main.history.filled_format", command));
        }
        catch (Exception ex)
        {
            AppLog.RecordException("command-history", ex);
            _showToast(Localization.TCurrent("main.history.send_failed"), ex.Message);
        }
    }

    public void OpenCommandCompletion()
    {
        var owner = _window();
        if (owner is null) return;
        var session = _workspace.SelectedSession;
        if (session is null) { _showToast(Localization.TCurrent("main.completion.title"), Localization.TCurrent("main.completion.no_terminal")); return; }
        var line = session.CurrentInputLine;
        var history = _services.CommandHistory.Search(null, 500).Select(e => e.Command);
        var candidates = CommandCompletionService.Suggest(line, history);
        if (candidates.Count == 0)
        {
            _showToast(Localization.TCurrent("main.completion.title"), Localization.TCurrent(string.IsNullOrWhiteSpace(line) ? "main.completion.empty_input" : "main.completion.no_match"));
            return;
        }
        var window = new CommandCompletionWindow(line, candidates,
            candidate => _ = session.SendInputAsync(Encoding.UTF8.GetBytes(candidate.Suffix)));
        _ = window.ShowDialog(owner);
    }

    public void ToggleRecording() => ToggleRecordingFormat(".cast");

    public void ToggleMottyrecRecording() => ToggleRecordingFormat(".mottyrec");

    private void ToggleRecordingFormat(string extension)
    {
        var session = _workspace.SelectedSession;
        if (session is null) { _showToast(Localization.TCurrent("main.recording.title"), Localization.TCurrent("main.recording.no_terminal")); return; }
        if (session.IsSensitive) { _showToast(Localization.TCurrent("main.recording.title"), Localization.TCurrent("main.recording.sensitive")); return; }
        if (session.IsRecording)
        {
            var previous = session.RecordingPath;
            session.StopRecording();
            AppLog.Info("recording", $"stopped {previous}");
            _showStatus(Localization.FormatCurrent("main.recording.stopped_format", previous));
            return;
        }
        try
        {
            var dir = Path.Combine(_services.DataDirectory, "recordings");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, $"terminal-{DateTime.Now:yyyyMMdd-HHmmss}{extension}");
            session.StartRecording(path);
            AppLog.Info("recording", $"started {path}");
            _showStatus(Localization.FormatCurrent("main.recording.recording_format", path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _showToast(Localization.TCurrent("main.recording.start_failed"), ex.Message);
        }
    }

    public async Task ReplayRecordingFileAsync(string path)
    {
        var owner = _window();
        if (owner is null || string.IsNullOrWhiteSpace(path)) return;
        try
        {
            var recording = AsciicastPlayer.Load(path);
            var window = new TerminalReplayWindow(recording);
            window.Show(owner);
            _showStatus(Localization.FormatCurrent("main.recording.replaying_format", recording.Summary));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            AppLog.RecordException("recording", ex);
            _showToast(Localization.TCurrent("main.recording.open_failed"), ex.Message);
        }
        await Task.CompletedTask;
    }

    public async Task ReplayRecordingAsync()
    {
        var owner = _window();
        if (owner is null) return;
        try
        {
            var path = await AppFileDialogService.PickOpenFileAsync(owner,
                Localization.TCurrent("main.recording.open_dialog_title"),
                filters: [AppFileDialogService.FileType(Localization.TCurrent("main.recording.filter"), "*.cast", "*.mottyrec")]);
            if (!string.IsNullOrEmpty(path)) await ReplayRecordingFileAsync(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.RecordException("recording", ex);
            _showToast(Localization.TCurrent("main.recording.open_failed"), ex.Message);
        }
    }

    public async Task CopyLastCommandBlockToClipboardAsync()
    {
        var block = _workspace.SelectedSession?.LastCommandBlock;
        if (block is null)
        {
            _showToast(Localization.TCurrent("main.command_block.title"), Localization.TCurrent("main.command_block.none"));
            return;
        }
        var text = string.IsNullOrEmpty(block.Command) ? block.Output : block.Command + "\n" + block.Output;
        try
        {
            var clipboard = _window()?.Clipboard;
            if (clipboard is not null) await clipboard.SetTextAsync(text);
            _showStatus(Localization.FormatCurrent("main.command_block.copied_format", block.Command));
        }
        catch (Exception ex)
        {
            AppLog.RecordException("command-block", ex);
            _showToast(Localization.TCurrent("main.command_block.copy_failed"), ex.Message);
        }
    }
}
