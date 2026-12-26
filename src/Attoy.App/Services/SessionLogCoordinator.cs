using Attoy.App.ViewModels;
using Attoy.Core.History;
using Attoy.Core.Settings;
using Attoy.Infrastructure.Logging;

namespace Attoy.App.Services;

/// <summary>
/// Owns the mapping between live terminal sessions and local session-log rows.
/// Keeps session logging, optional command-history capture and input auditing out
/// of the main window view model so it can be tested and reused by future windows.
/// </summary>
public sealed class SessionLogCoordinator
{
    private readonly SessionLogStore _logs;
    private readonly SettingsService _settings;
    private readonly CommandHistoryStore _history;
    private readonly Action? _changed;
    private readonly Dictionary<TerminalSessionViewModel, string> _sessionLogIds = [];

    public SessionLogCoordinator(SessionLogStore logs, SettingsService settings, CommandHistoryStore history, Action? changed = null)
    {
        _logs = logs ?? throw new ArgumentNullException(nameof(logs));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _history = history ?? throw new ArgumentNullException(nameof(history));
        _changed = changed;
    }

    public int ActiveCount => _sessionLogIds.Count;

    public string? LogIdFor(TerminalSessionViewModel session) =>
        _sessionLogIds.TryGetValue(session, out var id) ? id : null;

    public void Attach(TerminalSessionViewModel session)
    {
        if (session.IsSensitive) return;
        if (_sessionLogIds.ContainsKey(session)) return;
        try
        {
            string kind = "local";
            string? hostId = null, address = null, user = null;
            var protocol = "local";
            var label = session.Title;
            if (session is SshTerminalViewModel ssh)
            {
                kind = "ssh";
                hostId = ssh.HostId;
                label = ssh.HostLabel;
                address = ssh.HostAddress;
                user = ssh.HostUser;
                protocol = ssh.HostProtocol.ToString();
            }
            var logId = _logs.StartSession(kind, label, hostId, address, user, protocol);
            _sessionLogIds[session] = logId;
            session.CommandSubmitted += command =>
            {
                if (ReadBool("command_history_enabled", true))
                {
                    try
                    {
                        var source = session is SshTerminalViewModel ssh ? ssh.HostLabel : "本地终端";
                        _history.Add(command, source);
                    }
                    catch (Exception ex) { AppLog.RecordException("command-history", ex); }
                }
                if (ReadBool("session_log_input", false))
                {
                    try { _logs.AppendInput(logId, command); }
                    catch (Exception ex) { AppLog.RecordException("session-log", ex); }
                }
                _changed?.Invoke();
            };
            _changed?.Invoke();
        }
        catch (Exception ex)
        {
            AppLog.RecordException("session-log", ex);
        }
    }

    public void End(TerminalSessionViewModel session)
    {
        if (!_sessionLogIds.Remove(session, out var logId)) return;
        try
        {
            _logs.EndSession(logId, "关闭会话");
            _changed?.Invoke();
        }
        catch (Exception ex)
        {
            AppLog.RecordException("session-log", ex);
        }
    }

    public void EndAll(string reason = "关闭窗口")
    {
        foreach (var pair in _sessionLogIds.ToList())
        {
            _sessionLogIds.Remove(pair.Key);
            try { _logs.EndSession(pair.Value, reason); }
            catch (Exception ex) { AppLog.RecordException("session-log", ex); }
        }
        _changed?.Invoke();
    }

    private bool ReadBool(string key, bool fallback)
    {
        try { return _settings.GetBool(key); }
        catch (Exception) { return fallback; }
    }
}
