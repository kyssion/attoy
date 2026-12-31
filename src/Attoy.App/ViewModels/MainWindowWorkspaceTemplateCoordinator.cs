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
                var proceed = await _dialogs.ConfirmAsync("工作区包含缺失主机",
                    $"模板引用的主机已不存在（{string.Join("、", missingHosts)}）。是否跳过缺失主机继续打开其余终端？",
                    "继续打开", "取消");
                if (!proceed) return;
                var remove = await _dialogs.ConfirmAsync("移除缺失主机条目",
                    $"是否从{(string.IsNullOrEmpty(template.Id) ? "当前临时工作区" : "工作区模板")}中移除 {missingHosts.Count} 个缺失主机条目？选择「保留并跳过」只影响本次打开。",
                    "移除缺失条目", "保留并跳过");
                if (remove)
                {
                    var filtered = template with
                    {
                        Terminals = template.Terminals.Where(t => t.IsLocal || t.HostId is null || _services.Hosts.Get(t.HostId) is not null).ToList(),
                    };
                    if (filtered.Terminals.Count == 0)
                    {
                        _showToast("工作区为空", "移除缺失主机后没有可打开的终端。");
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
                                _showStatus("已从工作区模板移除缺失主机条目。");
                            }
                        }
                        catch (Exception ex) when (ex is WorkspaceValidationException or ConfigConflictException or ConfigStoreException)
                        {
                            _showToast("更新模板失败", "仍按当前打开流程继续：" + ex.Message);
                        }
                    }
                }
            }
        }
        var requiredTabs = template.Layout == WorkspaceLayout.Tabs ? template.Terminals.Count : 1;
        if (_workspace.TabCount + requiredTabs > _workspace.MaxTabs)
        {
            _showToast("标签数量已达上限", $"打开该工作区需要 {requiredTabs} 个标签，当前窗口最多 {_workspace.MaxTabs} 个标签。");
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
        var text = $"已打开工作区「{template.Name}」：{prepared.Count} 个终端";
        if (missing > 0) text += $"，{missing} 个缺失或取消的主机已跳过";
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
        var name = await _dialogs.PromptTextAsync("保存当前布局为模板", "我的工作区");
        if (string.IsNullOrWhiteSpace(name)) return;
        var saved = SaveCurrentWorkspaceTemplate(name, out var error);
        if (saved is null)
        {
            _workspacesPage.StatusMessage = "保存工作区模板失败：" + error;
            _showToast("保存工作区模板失败", error);
            return;
        }
        _workspacesPage.StatusMessage = $"已保存工作区模板「{saved.Name}」（{saved.Terminals.Count} 个终端 · {saved.Layout}）。";
        _showStatus(_workspacesPage.StatusMessage);
    }
}
