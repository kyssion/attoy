using Attoy.App.Services;
using Avalonia.Threading;

namespace Attoy.App.ViewModels;

/// <summary>Owns terminal bell throttling, system notification callbacks and last-notification text.</summary>
internal sealed class MainWindowNotificationCoordinator
{
    private readonly ISystemNotifier _notifier;
    private readonly TimeProvider _time;
    private readonly TerminalWorkspaceViewModel _workspace;
    private readonly Action<string, string> _showToast;
    private readonly Func<string, bool, bool> _readSettingBool;
    private readonly Action _focusNotificationTarget;
    private readonly Dictionary<TerminalSessionViewModel, DateTimeOffset> _lastBell = [];

    public MainWindowNotificationCoordinator(
        ISystemNotifier notifier,
        TimeProvider time,
        TerminalWorkspaceViewModel workspace,
        Action<string, string> showToast,
        Func<string, bool, bool> readSettingBool,
        Action focusNotificationTarget)
    {
        _notifier = notifier;
        _time = time;
        _workspace = workspace;
        _showToast = showToast;
        _readSettingBool = readSettingBool;
        _focusNotificationTarget = focusNotificationTarget;
    }

    public string LastNotificationText { get; set; } = string.Empty;
    public TerminalSessionViewModel? LastNotifiedSession { get; private set; }

    public void OnBellRequested(TerminalSessionViewModel session)
    {
        var now = _time.GetUtcNow();
        if (_lastBell.TryGetValue(session, out var last) && now - last < TimeSpan.FromSeconds(2)) return;
        _lastBell[session] = now;
        var tab = _workspace.Tabs.FirstOrDefault(candidate =>
            candidate.Panes.Any(pane => pane.Sessions.Contains(session)));
        var title = tab?.TabTitle ?? Localization.TCurrent("main.notify.bell_title_fallback");
        LastNotifiedSession = session;
        if (!_readSettingBool("bell_notifications", true))
        {
            if (tab is not null) tab.HasBellAlert = false;
            return;
        }
        var body = Localization.FormatCurrent("main.notify.bell_body_format", title);
        LastNotificationText = body;
        _showToast(Localization.TCurrent("main.notify.bell_toast_title"), body);
        if (_readSettingBool("notifications_enabled", true))
            NotifyWithFocus("Attoy · " + title, body, session);
    }

    public void NotifyWithFocus(string title, string body, TerminalSessionViewModel? session)
    {
        LastNotifiedSession = session;
        _notifier.Notify(title, body, () => Dispatcher.UIThread.Post(_focusNotificationTarget));
    }
}
