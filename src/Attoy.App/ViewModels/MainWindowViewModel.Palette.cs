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
        Commands.Register(new AppCommand("app.command_palette", Localization.TCurrent("command.app.command_palette.title"), Localization.TCurrent("command.app.command_palette.subtitle"), Localization.TCurrent("command.app.command_palette.category"), "CtrlOrCmd+Shift+P", OpenCommandPalette));
        Commands.Register(new AppCommand("app.lock", Localization.TCurrent("command.app.lock.title"), Localization.TCurrent("command.app.lock.subtitle"), Localization.TCurrent("command.app.lock.category"), "CtrlOrCmd+Shift+L", LockAppShortcut, () => _services.Lock.HasPassword));
        Commands.Register(new AppCommand("app.export_diagnostics", Localization.TCurrent("command.app.export_diagnostics.title"), Localization.TCurrent("command.app.export_diagnostics.subtitle"), Localization.TCurrent("command.app.export_diagnostics.category"), null, ExportDiagnostics));
        Commands.Register(new AppCommand("ai.open", Localization.TCurrent("command.ai.open.title"), Localization.TCurrent("command.ai.open.subtitle"), Localization.TCurrent("command.ai.open.category"), null, OpenAiAssistant));
        Commands.Register(new AppCommand("ai.audit", Localization.TCurrent("command.ai.audit.title"), Localization.TCurrent("command.ai.audit.subtitle"), Localization.TCurrent("command.ai.audit.category"), null, OpenAiAudit));
        Commands.Register(new AppCommand("transfer.center", Localization.TCurrent("command.transfer.center.title"), Localization.TCurrent("command.transfer.center.subtitle"), Localization.TCurrent("command.transfer.center.category"), null, OpenTransferCenter));
        Commands.Register(new AppCommand("monitor.open", Localization.TCurrent("command.monitor.open.title"), Localization.TCurrent("command.monitor.open.subtitle"), Localization.TCurrent("command.monitor.open.category"), null, () => Select("monitor")));
        Commands.Register(new AppCommand("process.open", Localization.TCurrent("command.process.open.title"), Localization.TCurrent("command.process.open.subtitle"), Localization.TCurrent("command.process.open.category"), null, OpenRemoteProcesses));
        Commands.Register(new AppCommand("terminal.new_tab", Localization.TCurrent("command.terminal.new_tab.title"), Localization.TCurrent("command.terminal.new_tab.subtitle"), Localization.TCurrent("command.terminal.new_tab.category"), null, () => _ = ShowNewTabPickerAsync()));
        Commands.Register(new AppCommand("terminal.new_local", Localization.TCurrent("command.terminal.new_local.title"), Localization.TCurrent("command.terminal.new_local.subtitle"), Localization.TCurrent("command.terminal.new_local.category"), "CtrlOrCmd+Shift+T", NewLocalTerminalShortcut));
        Commands.Register(new AppCommand("terminal.broadcast", Localization.TCurrent("command.terminal.broadcast.title"), Localization.TCurrent("command.terminal.broadcast.subtitle"), Localization.TCurrent("command.terminal.broadcast.category"), null, ToggleBroadcastInput));
        Commands.Register(new AppCommand("terminal.broadcast_targets", Localization.TCurrent("command.terminal.broadcast_targets.title"), Localization.TCurrent("command.terminal.broadcast_targets.subtitle"), Localization.TCurrent("command.terminal.broadcast_targets.category"), null, () => _ = ChooseBroadcastTargetsAsync()));
        Commands.Register(new AppCommand("terminal.lock_tab", Localization.TCurrent("command.terminal.lock_tab.title"), Localization.TCurrent("command.terminal.lock_tab.subtitle"), Localization.TCurrent("command.terminal.lock_tab.category"), null, ToggleSelectedTabLocked));
        Commands.Register(new AppCommand("terminal.close_others", Localization.TCurrent("command.terminal.close_others.title"), Localization.TCurrent("command.terminal.close_others.subtitle"), Localization.TCurrent("command.terminal.close_others.category"), null, CloseOtherTabs));
        Commands.Register(new AppCommand("terminal.close_right", Localization.TCurrent("command.terminal.close_right.title"), Localization.TCurrent("command.terminal.close_right.subtitle"), Localization.TCurrent("command.terminal.close_right.category"), null, CloseTabsToRight));
        Commands.Register(new AppCommand("terminal.split_columns", Localization.TCurrent("command.terminal.split_columns.title"), Localization.TCurrent("command.terminal.split_columns.subtitle"), Localization.TCurrent("command.terminal.split_columns.category"), null, () => _terminalWorkspace.SplitColumnsCommand.Execute(null)));
        Commands.Register(new AppCommand("terminal.split_rows", Localization.TCurrent("command.terminal.split_rows.title"), Localization.TCurrent("command.terminal.split_rows.subtitle"), Localization.TCurrent("command.terminal.split_rows.category"), null, () => _terminalWorkspace.SplitRowsCommand.Execute(null)));
        Commands.Register(new AppCommand("terminal.maximize_pane", Localization.TCurrent("command.terminal.maximize_pane.title"), Localization.TCurrent("command.terminal.maximize_pane.subtitle"), Localization.TCurrent("command.terminal.maximize_pane.category"), "CtrlOrCmd+Shift+M", ToggleMaximizeShortcut));
        Commands.Register(new AppCommand("terminal.close_pane", Localization.TCurrent("command.terminal.close_pane.title"), Localization.TCurrent("command.terminal.close_pane.subtitle"), Localization.TCurrent("command.terminal.close_pane.category"), null, () => _terminalWorkspace.CloseSelectedPaneCommand.Execute(null)));
        Commands.Register(new AppCommand("terminal.close_tab", Localization.TCurrent("command.terminal.close_tab.title"), Localization.TCurrent("command.terminal.close_tab.subtitle"), Localization.TCurrent("command.terminal.close_tab.category"), "CtrlOrCmd+W", CloseTabShortcut));
        Commands.Register(new AppCommand("terminal.toggle_output_log", Localization.TCurrent("command.terminal.toggle_output_log.title"), Localization.TCurrent("command.terminal.toggle_output_log.subtitle"), Localization.TCurrent("command.terminal.toggle_output_log.category"), null, ToggleOutputLogging));
        Commands.Register(new AppCommand("terminal.copy_last_block", Localization.TCurrent("command.terminal.copy_last_block.title"), Localization.TCurrent("command.terminal.copy_last_block.subtitle"), Localization.TCurrent("command.terminal.copy_last_block.category"), null, () => _ = CopyLastCommandBlockToClipboardAsync()));
        Commands.Register(new AppCommand("terminal.toggle_recording", Localization.TCurrent("command.terminal.toggle_recording.title"), Localization.TCurrent("command.terminal.toggle_recording.subtitle"), Localization.TCurrent("command.terminal.toggle_recording.category"), null, ToggleRecording));
        Commands.Register(new AppCommand("terminal.toggle_mottyrec", Localization.TCurrent("command.terminal.toggle_mottyrec.title"), Localization.TCurrent("command.terminal.toggle_mottyrec.subtitle"), Localization.TCurrent("command.terminal.toggle_mottyrec.category"), null, ToggleMottyrecRecording));
        Commands.Register(new AppCommand("terminal.replay_recording", Localization.TCurrent("command.terminal.replay_recording.title"), Localization.TCurrent("command.terminal.replay_recording.subtitle"), Localization.TCurrent("command.terminal.replay_recording.category"), null, () => _ = ReplayRecordingAsync()));
        Commands.Register(new AppCommand("terminal.history", Localization.TCurrent("command.terminal.history.title"), Localization.TCurrent("command.terminal.history.subtitle"), Localization.TCurrent("command.terminal.history.category"), "CtrlOrCmd+Shift+H", OpenCommandHistory));
        Commands.Register(new AppCommand("terminal.completion", Localization.TCurrent("command.terminal.completion.title"), Localization.TCurrent("command.terminal.completion.subtitle"), Localization.TCurrent("command.terminal.completion.category"), "CtrlOrCmd+Shift+J", OpenCommandCompletion));
        Commands.Register(new AppCommand("view.toggle_theme", Localization.TCurrent("command.view.toggle_theme.title"), Localization.TCurrent("command.view.toggle_theme.subtitle"), Localization.TCurrent("command.view.toggle_theme.category"), null, ToggleTheme));
        Commands.Register(new AppCommand("security.lock_vault", Localization.TCurrent("command.security.lock_vault.title"), Localization.TCurrent("command.security.lock_vault.subtitle"), Localization.TCurrent("command.security.lock_vault.category"), null, () =>
        {
            _services.Vault?.Lock();
            _settingsPage.RefreshVaultState();
            ShowStatus(Localization.TCurrent("main.status.vault_locked"));
        }));
        RegisterSnippetCommands();
        Commands.Register(new AppCommand("security.refresh_known_hosts", Localization.TCurrent("command.security.refresh_known_hosts.title"), Localization.TCurrent("command.security.refresh_known_hosts.subtitle"), Localization.TCurrent("command.security.refresh_known_hosts.category"), null, () =>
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
            Commands.Register(new AppCommand("snippet." + sn.Id, Localization.FormatCurrent("main.command.snippet_title_format", sn.Name), sn.Command, Localization.TCurrent("main.command.category_snippet"), sn.Shortcut, () => _ = SendSnippetAsync(sn)));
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
                Localization.FormatCurrent("main.palette.go_page_format", nav.Title),
                nav.Glyph,
                Localization.TCurrent("main.palette.kind_page"),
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
                Localization.FormatCurrent("main.palette.connect_host_format", target.Label),
                $"{target.User}@{target.Address}:{target.Port}",
                Localization.TCurrent("main.palette.kind_host"),
                () => _ = ConnectToHostAsync(target)));
        }
        foreach (var template in _services.Workspaces.List())
        {
            var tpl = template;
            _allPaletteItems.Add(new PaletteItem(
                Localization.FormatCurrent("main.palette.open_workspace_format", tpl.Name),
                Localization.FormatCurrent("main.palette.workspace_detail_format", tpl.Terminals.Count, tpl.Layout, tpl.Columns),
                Localization.TCurrent("main.palette.kind_workspace"),
                () => _ = OpenWorkspaceTemplateAsync(tpl)));
        }
        foreach (var snippet in _services.Snippets.List())
        {
            var sn = snippet;
            _allPaletteItems.Add(new PaletteItem(
                Localization.FormatCurrent("main.palette.send_snippet_format", sn.Name),
                sn.Command.Replace("\r", "").Replace("\n", " ↵ "),
                Localization.TCurrent("main.palette.kind_snippet"),
                () => _ = SendSnippetAsync(sn)));
        }
        try
        {
            var noteQuery = CommandPaletteQuery.Trim();
            var notes = noteQuery.Length > 0
                ? _services.Notes.SearchNotes(noteQuery, limit: 20)
                : _services.Notes.ListNotes().Take(20).ToList();
            foreach (var note in notes)
            {
                var noteId = note.Id;
                var snippet = (note.Content ?? string.Empty).Replace("\r", string.Empty).Replace('\n', ' ');
                if (snippet.Length > 80) snippet = snippet[..80] + "…";
                var tags = note.Tags.Count == 0 ? string.Empty : " · " + string.Join(" ", note.Tags.Select(tag => "#" + tag));
                _allPaletteItems.Add(new PaletteItem(
                    Localization.FormatCurrent("main.palette.open_note_format", string.IsNullOrWhiteSpace(note.Title) ? Localization.TCurrent("notes.untitled") : note.Title),
                    string.IsNullOrWhiteSpace(snippet) ? tags.TrimStart(' ', '·') : snippet + tags,
                    Localization.TCurrent("main.palette.kind_note"),
                    () => OpenNoteFromPalette(noteId),
                    note.Title + " " + note.Content + " " + string.Join(" ", note.Tags)));
            }
        }
        catch (Exception) { }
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
                    Localization.FormatCurrent("main.palette.recent_connection_format", recent.Label),
                    $"{recent.User}@{recent.Address}:{recent.Port}",
                    Localization.TCurrent("main.palette.kind_recent"),
                    () => _ = ConnectToHostAsync(recent)));
            }
        }
        catch (Exception) { }
        PaletteItem? quickItem = null;
        if (QuickConnectParser.TryParse(CommandPaletteQuery, out var quick))
        {
            quickItem = new PaletteItem(
                Localization.FormatCurrent("main.palette.quick_connect_format", $"{quick.User}@{quick.Address}:{quick.Port}"),
                quick.Protocol == HostProtocol.Ssh
                    ? Localization.TCurrent("main.palette.quick_connect_ssh")
                    : Localization.FormatCurrent("main.palette.quick_connect_unsupported_format", quick.Protocol),
                Localization.TCurrent("main.palette.kind_quick_connect"),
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
                PinyinSearch.Matches(item.Kind, query) ||
                (item.SearchText is not null && PinyinSearch.Matches(item.SearchText, query)))
            {
                FilteredPaletteItems.Add(item);
            }
        }
        if (SelectedPaletteItem is not null && !FilteredPaletteItems.Contains(SelectedPaletteItem))
            SelectedPaletteItem = FilteredPaletteItems.FirstOrDefault();
    }
}
