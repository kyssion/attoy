using Attoy.App.Services;
using Attoy.Core.Hosts;
using Attoy.Core.Records;
using Attoy.Core.Workspaces;
using Avalonia.Controls;

namespace Attoy.App.ViewModels;

/// <summary>Opens, captures and saves workspace templates from the main window.</summary>
internal sealed class MainWindowWorkspaceTemplateCoordinator
{
    private readonly AppServices _services;
    private readonly TerminalWorkspaceViewModel _workspace;
    private readonly WorkspacesPageViewModel _workspacesPage;
    private readonly Func<Window?> _window;
    private readonly IDialogService _dialogs;
    private readonly Func<Host, bool, bool, Task<SshTerminalViewModel?>> _createHostSession;
    private readonly Action<string, string> _showToast;
    private readonly Action<string> _showStatus;
    private readonly Action _focusTerminalWorkspace;

    public MainWindowWorkspaceTemplateCoordinator(
        AppServices services,
        TerminalWorkspaceViewModel workspace,
        WorkspacesPageViewModel workspacesPage,
        Func<Window?> window,
        IDialogService dialogs,
        Func<Host, bool, bool, Task<SshTerminalViewModel?>> createHostSession,
        Action<string, string> showToast,
        Action<string> showStatus,
        Action focusTerminalWorkspace)
    {
        _services = services;
        _workspace = workspace;
        _workspacesPage = workspacesPage;
        _window = window;
        _dialogs = dialogs;
        _createHostSession = createHostSession;
        _showToast = showToast;
        _showStatus = showStatus;
        _focusTerminalWorkspace = focusTerminalWorkspace;
    }

    public async Task OpenWorkspaceTemplateAsync(WorkspaceTemplate template,
        Func<WorkspaceTerminal, Task<TerminalSessionViewModel?>>? factory = null)
    {
        if (factory is null)
        {
            var missingHosts = template.Terminals.Where(t => !t.IsLocal && t.HostId is not null)
                .Where(t => _services.Hosts.Get(t.HostId!) is null).Select(t => t.HostId!).Distinct(StringComparer.Ordinal).ToList();
            if (missingHosts.Count > 0 && _window() is not null)
            {
                var proceed = await _dialogs.ConfirmAsync(Localization.TCurrent("main.workspace.missing_hosts_title"),
                    Localization.FormatCurrent("main.workspace.missing_hosts_message_format", string.Join(Localization.TCurrent("common.list_separator"), missingHosts)),
                    Localization.TCurrent("main.workspace.continue_open"), Localization.TCurrent("common.cancel"));
                if (!proceed) return;
                var sourceName = Localization.TCurrent(string.IsNullOrEmpty(template.Id) ? "main.workspace.temporary" : "main.workspace.template");
                var remove = await _dialogs.ConfirmAsync(Localization.TCurrent("main.workspace.remove_missing_title"),
                    Localization.FormatCurrent("main.workspace.remove_missing_message_format", sourceName, missingHosts.Count),
                    Localization.TCurrent("main.workspace.remove_missing_action"), Localization.TCurrent("main.workspace.keep_and_skip"));
                if (remove)
                {
                    var filtered = template with
                    {
                        Terminals = template.Terminals.Where(t => t.IsLocal || t.HostId is null || _services.Hosts.Get(t.HostId) is not null).ToList(),
                    };
                    if (filtered.Terminals.Count == 0)
                    {
                        _showToast(Localization.TCurrent("main.workspace.empty_title"), Localization.TCurrent("main.workspace.empty_body"));
                        return;
                    }
                    template = filtered;
                    if (!string.IsNullOrEmpty(template.Id))
                    {
                        try
                        {
                            var revision = _services.Workspaces.GetRevision(template.Id);
                            if (revision is not null)
                            {
                                var known = _services.Hosts.List().ToDictionary(host => host.Id, host => host.Label, StringComparer.Ordinal);
                                _services.Workspaces.Update(template, revision, known);
                                _showStatus(Localization.TCurrent("main.workspace.removed_missing"));
                            }
                        }
                        catch (Exception ex) when (ex is WorkspaceValidationException or ConfigConflictException or ConfigStoreException)
                        {
                            _showToast(Localization.TCurrent("main.workspace.update_failed"), Localization.FormatCurrent("main.workspace.update_failed_body_format", ex.Message));
                        }
                    }
                }
            }
        }
        var requiredTabs = template.Layout == WorkspaceLayout.Tabs ? template.Terminals.Count : 1;
        if (_workspace.TabCount + requiredTabs > _workspace.MaxTabs)
        {
            _showToast(Localization.TCurrent("main.toast.tab_limit"), Localization.FormatCurrent("main.workspace.tab_limit_body_format", requiredTabs, _workspace.MaxTabs));
            return;
        }
        var prepared = new List<TerminalSessionViewModel>();
        var missing = 0;
        foreach (var terminal in template.Terminals)
        {
            if (factory is not null)
            {
                var created = await factory(terminal);
                if (created is null)
                {
                    missing++;
                    continue;
                }
                if (!string.IsNullOrWhiteSpace(terminal.Title)) created.Rename(terminal.Title);
                prepared.Add(created);
                continue;
            }
            if (terminal.IsLocal)
            {
                var options = new AppLaunchOptions
                {
                    LocalShell = terminal.LocalShell,
                    Command = terminal.Command,
                };
                var session = _workspace.CreateLocalSession(options);
                if (!string.IsNullOrWhiteSpace(terminal.Title)) session.Rename(terminal.Title);
                prepared.Add(session);
                continue;
            }
            var host = _services.Hosts.Get(terminal.HostId ?? string.Empty);
            if (host is null || host.Protocol != HostProtocol.Ssh)
            {
                missing++;
                continue;
            }
            var target = host with
            {
                LoginCommand = string.IsNullOrWhiteSpace(terminal.Command) ? host.LoginCommand : terminal.Command,
            };
            var ssh = await _createHostSession(target, false, false);
            if (ssh is null)
            {
                missing++;
                continue;
            }
            if (!string.IsNullOrWhiteSpace(terminal.Title)) ssh.Rename(terminal.Title);
            prepared.Add(ssh);
        }

        var groups = WorkspaceTemplateService.BuildWorkspaceLayoutGroups(template, prepared);
        var opened = 0;
        foreach (var group in groups)
        {
            _workspace.RestoreTab(group, 0, SplitOrientation.Columns, isMaximized: false,
                colorTag: null, isLocked: false, select: opened == 0, layout: WorkspaceTemplateService.WorkspacePaneLayout(template.Layout), gridColumns: template.Columns);
            foreach (var session in group)
            {
                if (session is LocalTerminalViewModel local) _ = local.StartAsync();
            }
            opened++;
        }
        if (prepared.Count > 0) _focusTerminalWorkspace();
        var text = Localization.FormatCurrent("main.workspace.opened_format", template.Name, prepared.Count);
        if (missing > 0) text += Localization.FormatCurrent("main.workspace.skipped_hosts_format", missing);
        AppLog.Info("workspace", text);
        _showStatus(text + "。");
    }

    public WorkspaceTemplate? CaptureCurrentWorkspaceTemplate(string name, out string error) =>
        WorkspaceTemplateService.Capture(_workspace.Tabs, name, out error);

    public WorkspaceTemplate? SaveCurrentWorkspaceTemplate(string name, out string error)
    {
        var template = CaptureCurrentWorkspaceTemplate(name, out error);
        if (template is null) return null;
        try
        {
            var known = _services.Hosts.List().ToDictionary(host => host.Id, host => host.Label, StringComparer.Ordinal);
            var saved = _services.Workspaces.Add(template, known);
            _workspacesPage.RefreshFromStore();
            return saved;
        }
        catch (Exception ex) when (ex is WorkspaceValidationException or ConfigStoreException or ConfigConflictException)
        {
            error = ex.Message;
            return null;
        }
    }

    public async Task CaptureCurrentWorkspaceAsync()
    {
        if (_window() is null) return;
        var name = await _dialogs.PromptTextAsync(Localization.TCurrent("main.workspace.save_prompt"), Localization.TCurrent("main.workspace.save_default_name"));
        if (string.IsNullOrWhiteSpace(name)) return;
        var saved = SaveCurrentWorkspaceTemplate(name, out var error);
        if (saved is null)
        {
            _workspacesPage.StatusMessage = Localization.FormatCurrent("main.workspace.save_failed_format", error);
            _showToast(Localization.TCurrent("main.workspace.save_failed_title"), error);
            return;
        }
        _workspacesPage.StatusMessage = Localization.FormatCurrent("main.workspace.saved_format", saved.Name, saved.Terminals.Count, saved.Layout);
        _showStatus(_workspacesPage.StatusMessage);
    }
}
