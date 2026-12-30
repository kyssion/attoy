using Attoy.App.Services;
using Attoy.Core.Hosts;
using Attoy.Core.Snippets;
using Attoy.Core.Workspaces;
using Avalonia.Input;

namespace Attoy.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private void RegisterCommands()
    {
        Commands.Register(new AppCommand("app.command_palette", "打开命令面板", "Ctrl/Cmd+Shift+P", "界面", "CtrlOrCmd+Shift+P", OpenCommandPalette));
        Commands.Register(new AppCommand("app.lock", "锁定应用", "Ctrl/Cmd+Shift+L", "安全", "CtrlOrCmd+Shift+L", LockAppShortcut, () => _services.Lock.HasPassword));
        Commands.Register(new AppCommand("app.export_diagnostics", "导出诊断包", "版本与日志摘要（脱敏）", "帮助", null, ExportDiagnostics));
        Commands.Register(new AppCommand("ai.open", "打开 AI 助手…", "Ask / Agent 模式 · 审批门 · 工具", "AI", null, OpenAiAssistant));
        Commands.Register(new AppCommand("ai.audit", "查看 AI 工具审计…", "本地 ai-audit.jsonl（参数脱敏摘要）", "AI", null, OpenAiAudit));
        Commands.Register(new AppCommand("transfer.center", "打开传输中心…", "上传/下载队列、速度/ETA、筛选、批量重试/取消/清理", "文件", null, OpenTransferCenter));
        Commands.Register(new AppCommand("monitor.open", "打开监控台", "实时 CPU / 内存 / 网络采样（需已连接 SSH 终端）", "监控", null, () => Select("monitor")));
        Commands.Register(new AppCommand("process.open", "打开远程进程管理…", "当前 SSH 会话的进程列表 / SIGTERM / SIGKILL / nice", "监控", null, OpenRemoteProcesses));
        Commands.Register(new AppCommand("terminal.new_tab", "新建标签…", "主机 / 本地 Shell / ssh://", "终端", null, () => _ = ShowNewTabPickerAsync()));
        Commands.Register(new AppCommand("terminal.new_local", "新建本地终端", "Ctrl/Cmd+Shift+T", "终端", "CtrlOrCmd+Shift+T", NewLocalTerminalShortcut));
        Commands.Register(new AppCommand("terminal.broadcast", "切换分屏输入广播", "当前标签全部窗格", "终端", null, ToggleBroadcastInput));
        Commands.Register(new AppCommand("terminal.broadcast_targets", "选择广播输入目标…", "勾选接收广播的终端", "终端", null, () => _ = ChooseBroadcastTargetsAsync()));
        Commands.Register(new AppCommand("terminal.lock_tab", "锁定 / 解锁当前标签", "防止误关闭", "终端", null, ToggleSelectedTabLocked));
        Commands.Register(new AppCommand("terminal.close_others", "关闭其他标签", "保留当前标签", "终端", null, CloseOtherTabs));
        Commands.Register(new AppCommand("terminal.close_right", "关闭右侧标签", "当前标签之后", "终端", null, CloseTabsToRight));
        Commands.Register(new AppCommand("terminal.split_columns", "左右分屏", "当前标签", "终端", null, () => _terminalWorkspace.SplitColumnsCommand.Execute(null)));
        Commands.Register(new AppCommand("terminal.split_rows", "上下分屏", "当前标签", "终端", null, () => _terminalWorkspace.SplitRowsCommand.Execute(null)));
        Commands.Register(new AppCommand("terminal.maximize_pane", "最大化 / 还原当前窗格", "当前标签", "终端", "CtrlOrCmd+Shift+M", ToggleMaximizeShortcut));
        Commands.Register(new AppCommand("terminal.close_pane", "关闭当前窗格", "当前标签", "终端", null, () => _terminalWorkspace.CloseSelectedPaneCommand.Execute(null)));
        Commands.Register(new AppCommand("terminal.close_tab", "关闭当前标签", "Ctrl/Cmd+W", "终端", "CtrlOrCmd+W", CloseTabShortcut));
        Commands.Register(new AppCommand("terminal.toggle_output_log", "开始 / 停止当前终端输出日志", "写入数据目录 logs/terminal-*.log", "终端", null, ToggleOutputLogging));
        Commands.Register(new AppCommand("terminal.copy_last_block", "复制最近命令块（命令 + 输出）", "基于 Shell 集成 OSC 133", "终端", null, () => _ = CopyLastCommandBlockToClipboardAsync()));
        Commands.Register(new AppCommand("terminal.toggle_recording", "开始 / 停止当前终端录制（.cast）", "asciicast v2 .cast（仅输出）", "终端", null, ToggleRecording));
        Commands.Register(new AppCommand("terminal.toggle_mottyrec", "开始 / 停止当前终端录制（.mottyrec）", "Motty GOPREC 二进制 .mottyrec（仅输出）", "终端", null, ToggleMottyrecRecording));
        Commands.Register(new AppCommand("terminal.replay_recording", "打开录制文件回放…", ".cast / .mottyrec（安全回放，不执行内容）", "终端", null, () => _ = ReplayRecordingAsync()));
        Commands.Register(new AppCommand("terminal.history", "命令历史…", "Ctrl/Cmd+Shift+H", "终端", "CtrlOrCmd+Shift+H", OpenCommandHistory));
        Commands.Register(new AppCommand("terminal.completion", "命令补全…", "Ctrl/Cmd+Shift+J", "终端", "CtrlOrCmd+Shift+J", OpenCommandCompletion));
        Commands.Register(new AppCommand("view.toggle_theme", "切换深浅色", "外观", "设置", null, ToggleTheme));
        Commands.Register(new AppCommand("security.lock_vault", "锁定保险库", "安全", "安全", null, () =>
        {
            _services.Vault?.Lock();
            _settingsPage.RefreshVaultState();
            ShowStatus("保险库已锁定。");
        }));
        RegisterSnippetCommands();
        Commands.Register(new AppCommand("security.refresh_known_hosts", "刷新已知主机", "known_hosts", "安全", null, () =>
        {
            Select("known-hosts");
            _knownHostsPage.RefreshCommand.Execute(null);
        }));
    }

    private void RegisterSnippetCommands()
    {
        foreach (var snippet in _services.Snippets.List())
        {
            if (string.IsNullOrWhiteSpace(snippet.Shortcut)) continue;
            var sn = snippet;
            Commands.Register(new AppCommand("snippet." + sn.Id, "快捷命令：" + sn.Name, sn.Command, "快捷命令", sn.Shortcut, () => _ = SendSnippetAsync(sn)));
        }
    }

    private void RefreshSnippetCommands()
    {
        Commands.RemoveWhere(command => command.Id.StartsWith("snippet.", StringComparison.Ordinal));
        RegisterSnippetCommands();
        _settingsPage.RefreshEditableShortcuts();
    }

    public bool HandleCommandShortcut(Key key, KeyModifiers modifiers) =>
        Commands.TryExecuteGesture(key, modifiers);

    public void OpenCommandPalette()
    {
        CommandPaletteQuery = string.Empty;
        RebuildPalette();
        IsCommandPaletteOpen = true;
        SelectedPaletteItem = FilteredPaletteItems.FirstOrDefault();
    }

    public void CloseCommandPalette()
    {
        IsCommandPaletteOpen = false;
        FilteredPaletteItems.Clear();
        SelectedPaletteItem = null;
        CommandPaletteQuery = string.Empty;
    }

    partial void OnCommandPaletteQueryChanged(string value)
    {
        if (IsCommandPaletteOpen) RebuildPalette();
    }

    public void MovePaletteSelection(int delta)
    {
        if (FilteredPaletteItems.Count == 0) return;
        var index = SelectedPaletteItem is null ? -1 : FilteredPaletteItems.IndexOf(SelectedPaletteItem);
        var next = Math.Clamp(index + delta, 0, FilteredPaletteItems.Count - 1);
        if (index < 0 && delta < 0) next = 0;
        SelectedPaletteItem = FilteredPaletteItems[next];
    }

    public void ExecuteSelectedPaletteItem()
    {
        if (SelectedPaletteItem is not { } item) return;
        CloseCommandPalette();
        item.Execute();
    }

    private void RebuildPalette()
    {
        _allPaletteItems.Clear();
        foreach (var nav in NavItems.Where(item => item.IsVisibleInNav))
        {
            var id = nav.Id;
            _allPaletteItems.Add(new PaletteItem(
                $"前往：{nav.Title}",
                nav.Glyph,
                "页面",
                () => Select(id)));
        }
        foreach (var command in Commands.All)
        {
            var cmd = command;
            _allPaletteItems.Add(new PaletteItem(cmd.Title, cmd.Subtitle, cmd.Category, () => Commands.TryExecute(cmd.Id)));
        }
        foreach (var host in _services.Hosts.List().Where(h => h.Protocol == HostProtocol.Ssh))
        {
            var target = host;
            _allPaletteItems.Add(new PaletteItem(
                $"连接主机：{target.Label}",
                $"{target.User}@{target.Address}:{target.Port}",
                "主机",
                () => _ = ConnectToHostAsync(target)));
        }
        foreach (var template in _services.Workspaces.List())
        {
            var tpl = template;
            _allPaletteItems.Add(new PaletteItem(
                $"打开工作区：{tpl.Name}",
                $"{tpl.Terminals.Count} 个终端 · {tpl.Layout} · {tpl.Columns} 列",
                "工作区",
                () => _ = OpenWorkspaceTemplateAsync(tpl)));
        }
        foreach (var snippet in _services.Snippets.List())
        {
            var sn = snippet;
            _allPaletteItems.Add(new PaletteItem(
                $"发送快捷命令：{sn.Name}",
                sn.Command.Replace("\r", "").Replace("\n", " ↵ "),
                "快捷命令",
                () => _ = SendSnippetAsync(sn)));
        }
        try
        {
            var state = _services.SessionState.Load();
            foreach (var hostId in (state?.Tabs ?? []).SelectMany(tab => tab.Panes)
                         .Where(pane => pane.Kind == "ssh" && !string.IsNullOrWhiteSpace(pane.HostId))
                         .Select(pane => pane.HostId!)
                         .Distinct(StringComparer.Ordinal).Take(5))
            {
                var recentHost = _services.Hosts.Get(hostId);
                if (recentHost is null) continue;
                var recent = recentHost;
                _allPaletteItems.Add(new PaletteItem(
                    $"最近连接：{recent.Label}",
                    $"{recent.User}@{recent.Address}:{recent.Port}",
                    "最近连接",
                    () => _ = ConnectToHostAsync(recent)));
            }
        }
        catch (Exception) { }
        PaletteItem? quickItem = null;
        if (QuickConnectParser.TryParse(CommandPaletteQuery, out var quick))
        {
            quickItem = new PaletteItem(
                $"快速连接：{quick.User}@{quick.Address}:{quick.Port}",
                quick.Protocol == HostProtocol.Ssh ? "ssh:// 快速连接（不保存主机）" : $"{quick.Protocol}:// 快速连接（协议后端尚未接入）",
                "快速连接",
                () => _ = ConnectToHostAsync(quick));
            _allPaletteItems.Add(quickItem);
        }
        var query = CommandPaletteQuery.Trim();
        FilteredPaletteItems.Clear();
        foreach (var item in _allPaletteItems)
        {
            if (ReferenceEquals(item, quickItem) || query.Length == 0 ||
                PinyinSearch.Matches(item.Title, query) ||
                PinyinSearch.Matches(item.Subtitle, query) ||
                PinyinSearch.Matches(item.Kind, query))
            {
                FilteredPaletteItems.Add(item);
            }
        }
        if (SelectedPaletteItem is not null && !FilteredPaletteItems.Contains(SelectedPaletteItem))
            SelectedPaletteItem = FilteredPaletteItems.FirstOrDefault();
    }
}
