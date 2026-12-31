using System.Text;
using Attoy.App.Services;
using Attoy.Core.Triggers;
using Attoy.Terminal;
using Avalonia.Threading;

namespace Attoy.App.ViewModels;

/// <summary>Applies trigger/highlight configuration and executes trigger actions for a main window.</summary>
internal sealed class MainWindowTriggerCoordinator
{
    private readonly AppServices _services;
    private readonly TerminalWorkspaceViewModel _workspace;
    private readonly Action<string, string> _showToast;
    private readonly Action<string> _showStatus;
    private readonly Func<string, bool, bool> _readSettingBool;
    private readonly Action<string> _setLastNotification;
    private readonly Action<string, string, TerminalSessionViewModel?> _notifyWithFocus;
    private readonly Action<Uri> _launchUri;

    public MainWindowTriggerCoordinator(
        AppServices services,
        TerminalWorkspaceViewModel workspace,
        Action<string, string> showToast,
        Action<string> showStatus,
        Func<string, bool, bool> readSettingBool,
        Action<string> setLastNotification,
        Action<string, string, TerminalSessionViewModel?> notifyWithFocus,
        Action<Uri> launchUri)
    {
        _services = services;
        _workspace = workspace;
        _showToast = showToast;
        _showStatus = showStatus;
        _readSettingBool = readSettingBool;
        _setLastNotification = setLastNotification;
        _notifyWithFocus = notifyWithFocus;
        _launchUri = launchUri;
    }

    public void ApplyTriggerRules()
    {
        try
        {
            _workspace.TriggerEngine = TriggerRuleService.Create(_services.Triggers.List());
        }
        catch (Exception ex)
        {
            AppLog.RecordException("trigger", ex);
        }
    }

    public void ApplyHighlightRules()
    {
        try
        {
            _workspace.Highlighter = HighlightRuleService.Create(_services.Highlights.List(), ReadDisabledHighlightBuiltins(_services));
        }
        catch (Exception ex)
        {
            AppLog.RecordException("highlight", ex);
        }
    }

    public static IReadOnlyList<string> ReadDisabledHighlightBuiltins(AppServices services)
    {
        try { return services.Settings.Get<List<string>>("highlight_disabled_builtins") ?? []; }
        catch (Exception) { return []; }
    }

    public void OnTriggerFired(TerminalSessionViewModel session, TriggerFiring firing)
    {
        var action = firing.Action;
        if (action.DelayMs > 0)
        {
            _ = Task.Run(async () =>
            {
                try { await Task.Delay(action.DelayMs); } catch (Exception) { return; }
                Dispatcher.UIThread.Post(() => ApplyTriggerAction(session, firing));
            });
            return;
        }
        ApplyTriggerAction(session, firing);
    }

    public void ApplyTriggerAction(TerminalSessionViewModel session, TriggerFiring firing)
    {
        var action = firing.Action;
        var rule = firing.Rule;
        var resolvedText = firing.Text;
        if (action.VaultParameter)
        {
            if (_services.Vault is not { IsUnlocked: true } vault)
            {
                _showToast(Localization.TCurrent("main.trigger.title"), Localization.TCurrent("main.trigger.vault_locked"));
                return;
            }
            try { resolvedText = vault.GetSecret(firing.Text.Trim()) ?? string.Empty; }
            catch (Exception) { resolvedText = string.Empty; }
            if (string.IsNullOrEmpty(resolvedText))
            {
                _showToast(Localization.TCurrent("main.trigger.title"), Localization.FormatCurrent("main.trigger.vault_missing_format", firing.Text));
                return;
            }
        }
        switch (action.Kind)
        {
            case TriggerActionKind.SendText:
                var payload = resolvedText + (action.AppendEnter ? "\r" : string.Empty);
                _ = session.SendInputAsync(Encoding.UTF8.GetBytes(payload));
                break;
            case TriggerActionKind.Notify:
            case TriggerActionKind.Alert:
                var body = $"{rule.Name}：{firing.Text}";
                _setLastNotification(body);
                if (action.Kind == TriggerActionKind.Alert)
                    _showToast(Localization.TCurrent("main.trigger.title") + " · " + rule.Name, firing.Text);
                else
                    _showToast(Localization.FormatCurrent("main.trigger.alert_prefix", rule.Name), firing.Text);
                if (_readSettingBool("notifications_enabled", true))
                    _notifyWithFocus(Localization.TCurrent("main.trigger.notify_title"), body, session);
                break;
            case TriggerActionKind.RingBell:
                _showToast(Localization.TCurrent("main.trigger.title") + " · " + rule.Name, string.IsNullOrEmpty(firing.Text) ? Localization.TCurrent("main.trigger.bell_body") : firing.Text);
                break;
            case TriggerActionKind.SetTitle:
                session.Rename(firing.Text);
                foreach (var tab in _workspace.Tabs)
                    if (tab.Panes.Any(p => p.Sessions.Contains(session))) tab.RefreshTitle();
                break;
            case TriggerActionKind.RunCommand:
            case TriggerActionKind.InjectData:
                var commandPayload = resolvedText + (action.Kind == TriggerActionKind.RunCommand || action.AppendEnter ? "\r" : string.Empty);
                _ = session.SendInputAsync(Encoding.UTF8.GetBytes(commandPayload));
                break;
            case TriggerActionKind.HighlightText:
            case TriggerActionKind.HighlightLine:
                session.RequestTriggerHighlight(firing.Text, action.Kind == TriggerActionKind.HighlightLine);
                break;
            case TriggerActionKind.Hyperlink:
                if (Uri.TryCreate(firing.Text.Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
                {
                    try { _launchUri(uri); } catch (Exception) { }
                }
                else _showToast(Localization.TCurrent("main.trigger.hyperlink_title"), Localization.FormatCurrent("main.trigger.hyperlink_only_http_format", firing.Text));
                break;
            case TriggerActionKind.ReportDirectory:
                _showStatus(Localization.FormatCurrent("main.trigger.directory_format", session.Engine.CurrentDirectory ?? Localization.TCurrent("main.trigger.unknown_directory")));
                break;
            case TriggerActionKind.StopProcessing:
                break;
        }
        AppLog.Info("trigger", $"{rule.Name} -> {action.Kind}");
    }
}
