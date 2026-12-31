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
        ApplyRetention();
    }

    /// <summary>Applies the configured retention period to old local session logs (0 = keep).</summary>
    public int ApplyRetention()
    {
        try
        {
            var days = _settings.GetInt("session_log_retention_days");
            if (days <= 0) return 0;
            var removed = _logs.PruneOlderThan(DateTimeOffset.UtcNow.AddDays(-Math.Clamp(days, 1, 3650)));
            if (removed > 0) _changed?.Invoke();
            return removed;
        }
        catch (Exception ex)
        {
            AppLog.RecordException("session-log", ex);
            return 0;
        }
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
                var safeCommand = SessionLogRedactor.Redact(command);
                if (ReadBool("command_history_enabled", true))
                {
                    try
                    {
                        var source = session is SshTerminalViewModel ssh ? ssh.HostLabel : Localization.TCurrent("i18n.service.session_log.local_terminal");
                        _history.Add(safeCommand, source);
                    }
                    catch (Exception ex) { AppLog.RecordException("command-history", ex); }
                }
                if (ReadBool("session_log_input", false))
                {
                    try { _logs.AppendInput(logId, safeCommand); }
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

    public void End(TerminalSessionViewModel session, string? reason = null)
    {
        if (!_sessionLogIds.Remove(session, out var logId)) return;
        try
        {
            var safeReason = SessionLogRedactor.Redact(string.IsNullOrWhiteSpace(reason) ? Localization.TCurrent("i18n.service.session_log.close_session") : reason);
            _logs.EndSession(logId, safeReason);
            _changed?.Invoke();
        }
        catch (Exception ex)
        {
            AppLog.RecordException("session-log", ex);
        }
    }

    public void EndAll(string? reason = null)
    {
        var effectiveReason = reason ?? Localization.TCurrent("i18n.service.session_log.close_window");
        foreach (var pair in _sessionLogIds.ToList())
        {
            _sessionLogIds.Remove(pair.Key);
            try { _logs.EndSession(pair.Value, effectiveReason); }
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
