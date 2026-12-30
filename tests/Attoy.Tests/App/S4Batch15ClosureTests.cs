using System.Text;
using Attoy.Ai;
using Attoy.App.Controls;
using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.App.Views;
using Attoy.Core.Hosts;
using Attoy.Core.Identities;
using Attoy.Core.Records;
using Attoy.Core.Settings;
using Attoy.Core.Workspaces;
using Attoy.Import;
using Attoy.Infrastructure.Storage;
using Attoy.Notes;
using Attoy.Protocols.Ssh;
using Attoy.Sync;
using Attoy.Terminal;

namespace Attoy.Tests.App;

[TestClass]
public sealed class S4Batch15ClosureTests
{
    private string _dir = null!;
    private ConfigStore _store = null!;
    private SettingsService _settings = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-s4-b15-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _store = ConfigStore.Open(Path.Combine(_dir, "config.db"));
        _settings = new SettingsService(_store);
    }

    [TestCleanup]
    public void Cleanup()
    {
        _store.Dispose();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private sealed class ProbeSession : TerminalSessionViewModel
    {
        private readonly string _label;
        public ProbeSession(string label = "Probe") : base(TerminalPreferences.Default) => _label = label;
        public override string Title => string.IsNullOrWhiteSpace(CustomTitle) ? _label : CustomTitle!;
        public override string Subtitle => "probe";
        public bool Closed { get; private set; }
        public int Started { get; private set; }
        public override TerminalSessionViewModel? DuplicateSession() => new ProbeSession(_label + "-copy");
        public override Task StartAsync() { Started++; return Task.CompletedTask; }
        public override Task SendInputAsync(byte[] data) => Task.CompletedTask;
        public override void Resize(int columns, int rows) { }
        public override void Close() => Closed = true;
        public void Feed(string text) => FeedAndRedraw(Encoding.UTF8.GetBytes(text));
    }

    private sealed class EchoClient : IAiProviderClient
    {
        public Task<AiChatResponse> CompleteAsync(AiProvider provider, string? apiKey, IReadOnlyList<AiChatMessage> messages,
            IReadOnlyList<AiToolDefinition>? tools = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AiChatResponse("ok", 1, 1));
    }

    [TestMethod]
    public void Notes_repository_panel_crud_validation_search_dirty_and_sync_mapping_work()
    {
        var repo = new NoteRepository(_store);
        var panel = new NotesPanelViewModel(repo);
        Assert.IsEmpty(panel.Notes);
        Assert.IsFalse(panel.HasNotes);

        panel.NewNoteCommand.Execute(null);
        panel.NoteTitle = "  第一张笔记  ";
        panel.Content = "hello world";
        panel.TagsText = "tag1, tag2";
        panel.IsPinned = true;
        Assert.IsTrue(panel.IsDirty);
        panel.SaveCommand.Execute(null);
        Assert.IsFalse(panel.IsDirty, panel.StatusMessage);
        Assert.IsFalse(string.IsNullOrWhiteSpace(panel.StatusMessage));
        Assert.HasCount(1, panel.Notes);
        Assert.AreEqual("第一张笔记", panel.Notes[0].Title);
        Assert.IsTrue(panel.Notes[0].Note.IsPinned);
        CollectionAssert.AreEqual(new[] { "tag1", "tag2" }, panel.Notes[0].Note.Tags.ToList());

        panel.SearchQuery = "tag2";
        Assert.HasCount(1, panel.FilteredNotes);
        panel.SearchQuery = "missing";
        Assert.IsEmpty(panel.FilteredNotes);
        panel.SearchQuery = "world";
        Assert.HasCount(1, panel.FilteredNotes);
        panel.SearchQuery = string.Empty;

        panel.SelectedNote = panel.Notes[0];
        panel.Content = "changed";
        Assert.IsTrue(panel.IsDirty);
        panel.DiscardChanges();
        Assert.AreEqual("hello world", panel.Content);
        Assert.IsFalse(panel.IsDirty);

        panel.NewNoteCommand.Execute(null);
        panel.NoteTitle = "   ";
        panel.SaveCommand.Execute(null);
        StringAssert.Contains(panel.StatusMessage, "标题");
        Assert.HasCount(1, repo.ListNotes());

        // Repository validation and folders.
        Assert.ThrowsExactly<NoteValidationException>(() => repo.Save(new Note { Title = "bad\u0001title" }));
        Assert.ThrowsExactly<NoteValidationException>(() => repo.Save(new Note { Title = new string('x', Note.MaxTitleLength + 1) }));
        Assert.ThrowsExactly<NoteValidationException>(() => repo.Save(new Note { Title = "tags", Tags = Enumerable.Range(0, Note.MaxTags + 1).Select(i => "t" + i).ToList() }));
        var folder = repo.SaveFolder(new NoteFolder { Name = "工作" });
        Assert.IsFalse(string.IsNullOrWhiteSpace(folder.Id));
        Assert.HasCount(1, repo.ListFolders());
        Assert.ThrowsExactly<NoteValidationException>(() => repo.SaveFolder(new NoteFolder { Name = " " }));

        // Notes live in record storage and participate in the Notes sync scope.
        Assert.AreEqual(SyncScope.Notes, SyncScopeMapper.ScopeForKind(RecordKinds.Note));
        Assert.AreEqual(SyncScope.Notes, SyncScopeMapper.ScopeForKind(RecordKinds.NoteFolder));
        Assert.IsTrue(SyncScopeMapper.IsIncluded(RecordKinds.Note, SyncScope.Notes));

        panel.SelectedNote = panel.Notes[0];
        panel.DeleteCommand.Execute(null);
        Assert.IsEmpty(repo.ListNotes());
        Assert.HasCount(1, repo.ListFolders());
    }

    [TestMethod]
    public async Task Notes_page_side_panel_shares_vm_and_close_requires_confirmation_when_dirty()
    {
        var services = AppServiceFactory.Create(_store, _settings, new HostCatalog(_store), _dir);
        using var vm = new MainWindowViewModel(services, ownsSessionState: false);
        Assert.IsTrue(vm.FilteredNavItems.Any(i => i.Id == "notes"));
        vm.SelectCommand.Execute("notes");
        var page = vm.CurrentPage as NotesPanelViewModel;
        Assert.IsNotNull(page);

        page.NewNoteCommand.Execute(null);
        page.NoteTitle = "draft";
        Assert.IsTrue(page.IsDirty);

        vm.ToggleSidePanelCommand.Execute("notes");
        Assert.IsTrue(vm.HasSidePanel);
        Assert.AreSame(page, vm.SidePanelContent);

        // No window owner is attached in this unit context: confirmation resolves false and keeps the panel open.
        await vm.CloseSidePanelCommand.ExecuteAsync(null);
        Assert.IsTrue(vm.HasSidePanel);
        page.DiscardChanges();
        await vm.CloseSidePanelCommand.ExecuteAsync(null);
        Assert.IsFalse(vm.HasSidePanel);
    }

    [TestMethod]
    public void Toolbar_window_and_sftp_scopes_persist_hide_move_reset_and_report_errors()
    {
        var controller = new ToolbarDockController(_settings);
        Assert.HasCount(5, controller.WindowToolbarItems);
        Assert.HasCount(6, controller.SftpToolbarItems);
        Assert.IsTrue(controller.WindowToolbarItems.All(i => i.Scope == "window"));
        Assert.IsTrue(controller.SftpToolbarItems.All(i => i.Scope == "sftp"));
        Assert.IsTrue(controller.Move("window.settings", "left-bottom"));
        Assert.IsTrue(controller.Hide("sftp.upload"));
        Assert.IsFalse(controller.Move("missing.toolbar.item", "top-left"));
        Assert.IsFalse(string.IsNullOrWhiteSpace(controller.LastError));
        Assert.IsFalse(controller.Move("window.new-window", "invalid"));
        Assert.IsFalse(string.IsNullOrWhiteSpace(controller.LastError));

        var reloaded = new ToolbarDockController(_settings);
        Assert.AreEqual("left-bottom", reloaded.Find("window.settings")!.Zone);
        Assert.IsFalse(reloaded.IsVisible("sftp.upload"));
        Assert.DoesNotContain("sftp.upload", reloaded.SftpToolbarItems.Select(i => i.Id).ToList());
        CollectionAssert.Contains(reloaded.WindowToolbarItems.Select(i => i.Id).ToList(), "window.settings");
        reloaded.Reset();
        Assert.AreEqual("top-right", reloaded.Find("window.settings")!.Zone);
        Assert.IsTrue(reloaded.IsVisible("sftp.upload"));
        Assert.HasCount(6, reloaded.SftpToolbarItems);

        var workspace = new TerminalWorkspaceViewModel(settings: _settings);
        Assert.AreSame(workspace.Toolbar, workspace.FilePanel.Toolbar);
        var errors = new List<string>();
        workspace.ToolbarError += errors.Add;
        workspace.ReportToolbarError("toolbar failed");
        CollectionAssert.AreEqual(new[] { "toolbar failed" }, errors);
        workspace.CloseAll();
    }

    [TestMethod]
    public void Window_toolbar_commands_execute_real_navigation_new_window_and_new_tab_paths()
    {
        var services = AppServiceFactory.Create(_store, _settings, new HostCatalog(_store), _dir);
        using var vm = new MainWindowViewModel(services, ownsSessionState: false);
        var newWindow = 0;
        vm.NewWindowRequested += () => newWindow++;
        vm.ExecuteWindowToolbarItem("window.new-window");
        Assert.AreEqual(1, newWindow);
        vm.ExecuteWindowToolbarItem("window.settings");
        Assert.IsInstanceOfType<SettingsPageViewModel>(vm.CurrentPage);
        var before = _settings.GetString("theme");
        vm.ExecuteWindowToolbarItem("window.toggle-theme");
        Assert.AreNotEqual(before, _settings.GetString("theme"));
        vm.ExecuteWindowToolbarItem("window.new-local");
        Assert.IsNotEmpty(vm.Workspace.Tabs);
        vm.Workspace.CloseAll();
    }

    [TestMethod]
    public async Task Pane_multi_tab_duplicate_switch_close_restore_and_nested_session_state_round_trip()
    {
        var workspace = new TerminalWorkspaceViewModel(settings: _settings);
        var first = new ProbeSession("one");
        var tab = workspace.AddTab(first);
        var pane = tab.Panes[0];
        Assert.HasCount(1, pane.Sessions);
        Assert.AreSame(first, tab.ActiveSession);

        var duplicate = workspace.DuplicatePaneSession(tab, pane) as ProbeSession;
        Assert.IsNotNull(duplicate);
        Assert.HasCount(2, pane.Sessions);
        Assert.AreSame(duplicate, pane.ActiveSession);
        Assert.AreEqual(2, pane.TabCount);
        Assert.AreEqual("one-copy", tab.TabTitle);
        Assert.AreEqual(1, duplicate.Started);

        workspace.SelectPaneSession(tab, pane, first);
        Assert.AreSame(first, pane.ActiveSession);
        Assert.AreEqual("one", tab.TabTitle);
        Assert.IsTrue(workspace.ClosePaneSession(tab, pane));
        Assert.IsTrue(first.Closed);
        Assert.IsFalse(duplicate.Closed);
        Assert.AreSame(duplicate, pane.ActiveSession);
        Assert.HasCount(1, pane.Sessions);

        // Nested pane-level tabs restore/capture.
        var a1 = new ProbeSession("a1");
        var a2 = new ProbeSession("a2");
        var b1 = new ProbeSession("b1");
        var b2 = new ProbeSession("b2");
        var restored = workspace.RestoreTab(
            [new[] { a1, a2 }, new[] { b1, b2 }],
            [1, 0], 1, SplitOrientation.Rows, isMaximized: false, colorTag: "blue", isLocked: false,
            select: false, layout: TerminalPaneLayout.Grid, gridColumns: 2);
        Assert.HasCount(2, restored.Panes);
        Assert.HasCount(2, restored.Panes[0].Sessions);
        Assert.HasCount(2, restored.Panes[1].Sessions);
        Assert.AreSame(a2, restored.Panes[0].ActiveSession);
        Assert.AreSame(b1, restored.Panes[1].ActiveSession);
        Assert.AreSame(restored.Panes[1], restored.ActivePane);
        Assert.AreEqual(SplitOrientation.Rows, restored.SplitOrientation);
        Assert.AreEqual(TerminalPaneLayout.Grid, restored.Layout);

        var captured = workspace.CaptureTabState(restored);
        Assert.HasCount(2, captured.Panes);
        Assert.HasCount(2, captured.Panes[0].Tabs!);
        Assert.AreEqual("a1", captured.Panes[0].Tabs![0].Title);
        Assert.AreEqual("a2", captured.Panes[0].Tabs![1].Title);
        Assert.AreEqual(1, captured.Panes[0].ActiveTabIndex);
        Assert.AreEqual(0, captured.Panes[1].ActiveTabIndex);
        Assert.AreEqual(1, captured.ActivePaneIndex);
        workspace.ValidatePaneStates();

        // Full MainWindowViewModel restore path with nested pane tabs.
        var services = AppServiceFactory.Create(_store, _settings, new HostCatalog(_store), _dir);
        using var vm = new MainWindowViewModel(services, ownsSessionState: false);
        var state = new SessionState(
        [
            new SessionTabState(
            [
                new SessionPaneState("local", Title: "p2", Tabs:
                [
                    new SessionPaneState("local", Title: "p1"),
                    new SessionPaneState("local", Title: "p2"),
                ], ActiveTabIndex: 1),
                new SessionPaneState("local", Title: "q1", Tabs:
                [
                    new SessionPaneState("local", Title: "q1"),
                ], ActiveTabIndex: 0),
            ], ActivePaneIndex: 1)
        ]);
        var restoredCount = await vm.ApplySessionStateAsync(state, pane => new ProbeSession(pane.Title ?? "restored"));
        Assert.AreEqual(1, restoredCount);
        var windowTab = vm.Workspace.Tabs.Last();
        Assert.HasCount(2, windowTab.Panes);
        Assert.HasCount(2, windowTab.Panes[0].Sessions);
        Assert.AreEqual("p2", windowTab.Panes[0].Session.Title);
        Assert.AreEqual("q1", windowTab.Panes[1].Session.Title);
        Assert.AreSame(windowTab.Panes[1], windowTab.ActivePane);
        vm.Workspace.CloseAll();
        workspace.CloseAll();
    }

    [TestMethod]
    public void Collapsed_command_block_rows_are_excluded_from_search_selection_and_copy_text()
    {
        var engine = new TerminalEmulator(40, 8);
        engine.Feed(Encoding.UTF8.GetBytes("\x1b]133;A\u0007$ \x1b]133;C\u0007echo hi\r\nsecret-body\r\n\x1b]133;D;0\u0007"));
        Assert.HasCount(1, engine.CommandBlockRanges);
        var range = engine.CommandBlockRanges[0];
        var control = new TerminalControl { Terminal = engine };
        control.SetSearch("secret-body");
        Assert.AreNotEqual("无匹配", control.SearchStatus);
        Assert.IsFalse(control.IsLogicalRowHidden(range.StartRow));

        engine.CollapseCommandBlock(0);
        Assert.IsTrue(control.IsLogicalRowHidden(Math.Min(engine.TotalLines - 1, range.StartRow + 1)));
        control.SetSearch("secret-body");
        Assert.AreEqual("无匹配", control.SearchStatus);
        Assert.IsEmpty(TerminalSearch.FindMatches(engine, "secret-body", rowHidden: row => row > range.StartRow && row <= range.EndRow));
        var matches = TerminalSearch.FindMatches(engine, "echo", rowHidden: row => row > range.StartRow && row <= range.EndRow);
        Assert.HasCount(1, matches);
        Assert.AreEqual(range.StartRow, matches[0].Row);

        control.SelectAll();
        var selected = control.GetSelectionText();
        Assert.DoesNotContain("secret-body", selected);
        StringAssert.Contains(selected, "echo hi");

        engine.CollapseCommandBlock(0, false);
        control.SetSearch("secret-body");
        Assert.AreNotEqual("无匹配", control.SearchStatus);
        control.SelectAll();
        StringAssert.Contains(control.GetSelectionText(), "secret-body");
    }

    [TestMethod]
    public void Shell_encoding_factory_runtime_switch_validation_and_network_rtt_probe_work()
    {
        Assert.IsTrue(ShellEncoding.TryForName("gbk", out var gbkEncoder));
        var gbk = Encoding.GetEncoding("gbk");
        var raw = gbk.GetBytes("中文");
        var converted = gbkEncoder.ToEmulator(raw);
        Assert.AreEqual("中文", Encoding.UTF8.GetString(converted));
        Assert.AreEqual("中文", Encoding.UTF8.GetString(ShellEncoding.ForName("utf-8").FromEmulator(Encoding.UTF8.GetBytes("中文"))));
        CollectionAssert.Contains(ShellEncoding.SupportedNames.ToList(), "gbk");
        Assert.IsFalse(ShellEncoding.TryForName("definitely-not-a-charset", out _));
        Assert.IsTrue(ShellEncoding.TryForName("utf8", out var utf8));
        Assert.AreEqual("utf-8", utf8.Name);

        var host = new Host { Id = "h-enc", Label = "enc", Address = "127.0.0.1", Port = 22, User = "u", Protocol = HostProtocol.Ssh };
        var options = new SshConnectOptions { Host = "127.0.0.1", Port = 22, User = "u" };
        var ssh = new SshTerminalViewModel(host, options);
        Assert.AreEqual("utf-8", ssh.EncodingName);
        Assert.IsTrue(ssh.SetOutputEncoding("gbk"));
        Assert.AreEqual("gbk", ssh.EncodingName);
        Assert.IsTrue(ssh.SetOutputEncoding("utf-8"));
        Assert.AreEqual("utf-8", ssh.EncodingName);
        Assert.IsFalse(ssh.SetOutputEncoding("bad-charset"));
        Assert.AreEqual("utf-8", ssh.EncodingName);
        Assert.IsFalse(ssh.IsReusingConnection);
        Assert.IsFalse(new ProbeSession().SetOutputEncoding("gbk"));

        ssh.ShowLatency = true;
        var measured = ssh.ProbeNetworkRttAsync().GetAwaiter().GetResult();
        Assert.IsNull(measured); // not connected and no probe hook
        ssh.RttProbe = _ => Task.FromResult<int?>(42);
        measured = ssh.ProbeNetworkRttAsync().GetAwaiter().GetResult();
        Assert.AreEqual(42, measured);
        Assert.AreEqual(42, ssh.NetworkRttMs);
        Assert.AreEqual("RTT 42 ms", ssh.LatencyText);
        ssh.ShowLatency = false;
        Assert.AreEqual(string.Empty, ssh.LatencyText);
        ssh.Close();
    }

    [TestMethod]
    public void Pinyin_ext_a_and_polyphonic_phrases_work_for_initials_full_and_matching()
    {
        Assert.AreEqual("cqyh", PinyinSearch.Initials("重庆银行"));
        Assert.AreEqual("chongqingyinhang", PinyinSearch.Full("重庆银行"));
        Assert.AreEqual("zhongyao", PinyinSearch.Full("重要"));
        Assert.AreEqual("yinyue", PinyinSearch.Full("音乐"));
        Assert.AreEqual("juese", PinyinSearch.Full("角色"));
        Assert.AreEqual("q", PinyinSearch.Initials("㐀"));
        Assert.AreEqual("qiu", PinyinSearch.Full("㐀"));
        Assert.IsTrue(PinyinSearch.Matches("重庆银行", "cqyh"));
        Assert.IsTrue(PinyinSearch.Matches("㐀", "qiu"));
    }

    [TestMethod]
    public void All_language_fold_ranges_cover_python_brackets_and_keep_brace_folds()
    {
        const string python = "def foo():\n    return 1\nnext()\n";
        var fold = EditorTextOperations.FindAllFoldRanges(python, "python");
        Assert.IsTrue(fold.Any(r => r.StartLine == 1 && r.EndLine == 2), string.Join(",", fold));
        var bracket = EditorTextOperations.FindIndentFoldRanges("items[\n  1,\n]\n", 2);
        Assert.IsTrue(bracket.Any(r => r.StartLine == 1 && r.EndLine == 2));
        var css = EditorTextOperations.FindAllFoldRanges("a {\n  color: red;\n}\n", "css");
        Assert.IsNotEmpty(css);
        Assert.IsTrue(EditorTextOperations.FindAllFoldRanges("a {\n  color: red;\n}\n", "css")
            .Any(r => r.StartLine == 1 && r.EndLine == 2));
        var vm = new FileEditorViewModel(new LocalFileBackend(),
            new FileEntry("sample.py", "/tmp/sample.py", 0, FileEntryKind.File, "rw-r--r--", null)) { Text = python };
        Assert.IsTrue(vm.ToggleFoldAtLine(1));
        Assert.IsTrue(vm.HasFolds);
        Assert.DoesNotContain("return 1", vm.DisplayText);
        vm.UnfoldAllCommand.Execute(null);
        Assert.IsFalse(vm.HasFolds);
    }

    [TestMethod]
    public async Task Ai_lifecycle_hooks_validate_save_dispatch_real_process_and_assistant_run_events()
    {
        var parsed = AiHookDispatcher.Parse("""[{"event":"run_completed","command":"echo ok"},{"event":"*","command":"cat","enabled":false}]""", out var error);
        Assert.AreEqual(string.Empty, error);
        Assert.HasCount(2, parsed);
        Assert.IsEmpty(AiHookDispatcher.Parse("""[{"event":"unknown","command":"x"}]""", out error));
        StringAssert.Contains(error, "不支持的 hook");
        Assert.IsEmpty(AiHookDispatcher.Parse("""[{"event":"run_started","command":""}]""", out error));
        Assert.IsNotEmpty(error);
        Assert.IsEmpty(AiHookDispatcher.Parse("""[{"event":"run_started","command":"x\u0001"}]""", out error));

        var settingsVm = new SettingsPageViewModel(_settings, _ => { });
        settingsVm.Ai.AiHooksText = """[{"event":"run_completed","command":"echo ok"}]""";
        settingsVm.Ai.SaveAiHooksCommand.Execute(null);
        Assert.IsFalse(string.IsNullOrWhiteSpace(settingsVm.Ai.AiHooksStatusMessage));
        Assert.AreEqual("run_completed", AiHookDispatcher.Parse(_settings.GetString("ai_lifecycle_hooks"), out _)[0].Event);
        Assert.AreEqual(SettingScope.Device, _settings.Registry.All.Single(d => d.Key == "ai_lifecycle_hooks").Scope);
        settingsVm.Ai.AiHooksText = "not-json";
        settingsVm.Ai.SaveAiHooksCommand.Execute(null);
        StringAssert.Contains(settingsVm.Ai.AiHooksStatusMessage, "JSON");

        var dispatcher = new AiHookDispatcher(_settings);
        var calls = new List<(AiHookDefinition Hook, string Event, string? Payload)>();
        dispatcher.Runner = (hook, ev, payload) => { calls.Add((hook, ev, payload)); return Task.CompletedTask; };
        await dispatcher.RunAsync("run_completed", "tool", true, "password=secret123");
        Assert.HasCount(1, calls);
        Assert.AreEqual("run_completed", calls[0].Event);
        StringAssert.Contains(calls[0].Payload ?? string.Empty, "run_completed");
        Assert.DoesNotContain("secret123", calls[0].Payload ?? string.Empty);
        await dispatcher.RunAsync("run_started");
        Assert.HasCount(1, calls);

        if (!OperatingSystem.IsWindows())
        {
            var captured = Path.Combine(_dir, "hook-stdin.json");
            _settings.Set("ai_lifecycle_hooks", AiHookDispatcher.Format([new AiHookDefinition("run_started", $"cat > '{captured}'")]));
            await new AiHookDispatcher(_settings).RunAsync("run_started", detail: "from-process");
            Assert.IsTrue(File.Exists(captured));
            var json = await File.ReadAllTextAsync(captured);
            StringAssert.Contains(json, "run_started");
            StringAssert.Contains(json, "from-process");
        }

        _settings.Set("ai_lifecycle_hooks", AiHookDispatcher.Format([new AiHookDefinition("*", "ignored")]));
        var events = new List<string>();
        var assistantHooks = new AiHookDispatcher(_settings)
        {
            Runner = (hook, ev, _) => { events.Add(ev); return Task.CompletedTask; },
        };
        var catalog = new AiProviderCatalog(_store);
        catalog.Add(new AiProvider { Name = "fake", Endpoint = "https://ai.example/v1", Model = "m" });
        var assistant = new AiAssistantViewModel(catalog, null, new EchoClient(), settings: _settings, hooks: assistantHooks);
        assistant.InputText = "hello";
        await assistant.SendCommand.ExecuteAsync(null);
        CollectionAssert.Contains(events, "run_started");
        CollectionAssert.Contains(events, "run_completed");
    }

    [TestMethod]
    public void Workpaces_draft_title_and_fold_toggle_flow_through_open_draft()
    {
        var catalog = new WorkspaceCatalog(_store);
        var vm = new WorkspacesPageViewModel(catalog);
        WorkspaceTemplate? opened = null;
        vm.OpenDraftRequested += template => opened = template;
        vm.BeginNewCommand.Execute(null);
        vm.AddTerminalCommand.Execute(null);
        Assert.IsTrue(vm.IsDraftOptionsExpanded);
        Assert.IsNotEmpty(vm.DraftToggleLabel);
        vm.DraftTitle = "  我的草稿  ";
        vm.ToggleDraftOptionsCommand.Execute(null);
        Assert.IsFalse(vm.IsDraftOptionsExpanded);
        Assert.IsNotEmpty(vm.DraftToggleLabel);
        vm.OpenDraftCommand.Execute(null);
        Assert.IsNotNull(opened);
        Assert.AreEqual("我的草稿", opened!.Name);
        Assert.AreEqual("我的草稿", vm.DraftTitle);
        StringAssert.Contains(vm.StatusMessage, "我的草稿");
        vm.ToggleDraftOptionsCommand.Execute(null);
        Assert.IsTrue(vm.IsDraftOptionsExpanded);
    }

    [TestMethod]
    public void Color_picker_parse_normalize_and_unified_file_dialog_types_are_stable()
    {
        Assert.IsTrue(ColorPickerDialog.TryParseHex("#112233", out var color));
        Assert.AreEqual((byte)0x11, color.R);
        Assert.AreEqual((byte)0x22, color.G);
        Assert.AreEqual((byte)0x33, color.B);
        Assert.IsTrue(ColorPickerDialog.TryParseHex("aabbcc", out _));
        Assert.IsFalse(ColorPickerDialog.TryParseHex("red", out _));
        Assert.IsFalse(ColorPickerDialog.TryParseHex("#12345", out _));
        Assert.AreEqual("#112233", ColorPickerDialog.Normalize("112233"));
        Assert.AreEqual("#000000", ColorPickerDialog.Normalize(null));
        Assert.IsNotEmpty(ColorPickerDialog.Presets);
        var filter = AppFileDialogService.FileType("Text", "*.txt", "*.md");
        Assert.AreEqual("Text", filter.Name);
        Assert.HasCount(2, filter.Patterns!.ToList());
    }

    [TestMethod]
    public async Task Composition_root_factory_background_task_events_and_monitor_task_ui_work()
    {
        var services = AppServiceFactory.Create(_store, _settings, new HostCatalog(_store), _dir);
        using (services)
        {
            var taskEvents = new List<AppTaskChangedEvent>();
            using var sub = services.Events.Subscribe<AppTaskChangedEvent>(taskEvents.Add);
            var monitor = new MonitorPageViewModel(() => [], tasks: services.BackgroundTasks);
            Assert.AreEqual(0, monitor.ActiveTaskCount);
            StringAssert.Contains(monitor.BackgroundTaskSummary, "已完成 0");
            await services.BackgroundTasks.RunAsync("b15-task", _ => Task.CompletedTask);
            WaitUntil(() => services.BackgroundTasks.CompletedCount == 1);
            monitor.RefreshTasks();
            Assert.IsTrue(taskEvents.Any(e => e.Name == "b15-task" && e.Status == "completed"));
            Assert.IsTrue(monitor.HasRecentTasks);
            Assert.IsTrue(monitor.RecentTasks.Any(r => r.Name == "b15-task"));
            WaitUntil(() => monitor.RecentTasks.Any(r => r.Name == "b15-task"));
            monitor.CancelAllBackgroundTasksCommand.Execute(null);

            var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var hanging = services.BackgroundTasks.RunAsync("b15-hang", token => gate.Task.WaitAsync(token));
            WaitUntil(() => services.BackgroundTasks.ActiveCount == 1);
            monitor.RefreshTasks();
            Assert.AreEqual(1, monitor.ActiveTaskCount);
            monitor.CancelAllBackgroundTasksCommand.Execute(null);
            await hanging;
            monitor.Dispose();
        }
    }

    [TestMethod]
    public void Import_fixtures_cover_client_formats_and_hosts_viewmodel_options()
    {
        var fixtures = Path.Combine(FindRepoRoot(), "tests", "Attoy.Tests", "Import", "Fixtures");
        Assert.IsTrue(Directory.Exists(fixtures), "missing fixtures directory: " + fixtures);
        var openssh = Path.Combine(fixtures, "openssh_config");
        var putty = Path.Combine(fixtures, "putty.reg");
        var xshell = Path.Combine(fixtures, "xshell_web.xsh");
        var moba = Path.Combine(fixtures, "MobaXterm.ini");
        var winscp = Path.Combine(fixtures, "WinSCP.ini");
        var wind = Path.Combine(fixtures, "user.sessions");
        var electerm = Path.Combine(fixtures, "electerm.json");
        var tabby = Path.Combine(fixtures, "tabby_config.yaml");
        foreach (var path in new[] { openssh, putty, xshell, moba, winscp, wind, electerm, tabby })
            Assert.IsTrue(File.Exists(path), "missing fixture: " + path);
        Assert.AreEqual("openssh", HostsPageViewModel.DetectImporter(openssh));
        Assert.AreEqual("putty", HostsPageViewModel.DetectImporter(putty));
        Assert.AreEqual("xshell", HostsPageViewModel.DetectImporter(xshell));
        Assert.AreEqual("mobaxterm", HostsPageViewModel.DetectImporter(moba));
        Assert.AreEqual("winscp", HostsPageViewModel.DetectImporter(winscp));
        Assert.AreEqual("windterm", HostsPageViewModel.DetectImporter(wind));
        Assert.AreEqual("electerm", HostsPageViewModel.DetectImporter(electerm));
        Assert.AreEqual("tabby", HostsPageViewModel.DetectImporter(tabby));

        var hosts = new HostCatalog(_store);
        var imports = new HostImportService(hosts);
        var vm = new HostsPageViewModel(hosts, imports: imports);
        vm.SelectedImporterOption = vm.ImporterOptions.Single(o => o.Id == "openssh");
        Assert.HasCount(HostImportService.BuiltIn.Count + 1, vm.ImporterOptions);
        vm.ImportWithOptions("openssh", openssh);
        StringAssert.Contains(vm.ImportStatusMessage, "新增");
        Assert.IsTrue(hosts.List().Any(h => h.Address == "10.0.0.10"));
    }

    [TestMethod]
    public async Task All_seven_cli_adapters_discover_models_through_scripted_real_processes()
    {
        if (OperatingSystem.IsWindows()) return;
        var script = Path.Combine(_dir, "fake-cli");
        await File.WriteAllTextAsync(script, """
            #!/bin/sh
            case "$*" in
              *--disable-slash-commands*) printf '%s\n' '{"type":"control_response","response":{"request_id":"attoy-models","subtype":"success","response":{"models":[{"value":"claude-one"}]}}}';;
              *--print*) printf '%s\n' '{"type":"control_response","response":{"request_id":"attoy-models","subtype":"success","response":{"models":[{"id":"buddy-one"}]}}}';;
              *--list-models*) printf 'MODEL\nvendor/qoder-one\n';;
              *--output-format*) printf '%s\n' '{"command":{"name":"models","data":{"models":[{"id":"anti-one"}]}}}';;
              *app-server*) printf '%s\n' '{"id":2,"result":{"data":[{"model":"gpt-one"}]}}';;
              *--mode*) printf '%s\n' '{"type":"response","id":"attoy-models","success":true,"data":{"models":[{"provider":"vendor","id":"pi-one"}]}}';;
              *models*) printf 'vendor/opencode-one\n';;
              *) exit 4;;
            esac
            """);
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var expected = new Dictionary<string, string>
        {
            ["claude-code"] = "claude-one",
            ["codex"] = "gpt-one",
            ["opencode"] = "vendor/opencode-one",
            ["pi"] = "vendor/pi-one",
            ["qoder"] = "vendor/qoder-one",
            ["codebuddy"] = "buddy-one",
            ["antigravity"] = "anti-one",
        };
        foreach (var (adapter, model) in expected)
        {
            var result = await AiCliModelService.DiscoverAsync(adapter, script, TimeSpan.FromSeconds(5));
            Assert.IsTrue(result.FromCli, adapter + ": " + result.Message);
            CollectionAssert.Contains(result.Models.ToList(), model, adapter + ": " + string.Join(",", result.Models));
        }
    }

    [TestMethod]
    public void Extracted_catalog_services_filter_search_places_and_autofill_consistently()
    {
        var settings = new SettingsPageViewModel(_settings, _ => { });
        settings.SearchQuery = "hooks";
        Assert.IsTrue(settings.FilteredSettingItems.Any(i => i.Key == "ai_lifecycle_hooks"));
        var categories = SettingsSearchService.Filter("terminal", settings.Categories);
        Assert.IsTrue(categories.Categories.Any(c => c.Id == "terminal"));
        Assert.IsTrue(SettingsSearchService.Entries.Any(e => e.Key == "terminal_font_size"));

        var crumbs = FileBrowserCatalogService.BuildBreadcrumbs("/tmp/a/b", isRemote: true);
        CollectionAssert.Contains(crumbs.Select(c => c.Name).ToList(), "a");
        Assert.AreEqual("/tmp/a/b", crumbs[^1].Path);
        var entries = FileBrowserCatalogService.Organize(
        [
            new FileEntry("z.txt", "/z.txt", 5, FileEntryKind.File, "rw", null),
            new FileEntry("dir", "/dir", 0, FileEntryKind.Directory, "rwx", null),
        ], FileSortMode.Name, sortDescending: false);
        Assert.AreEqual("dir", entries[0].Name);

        var hosts = new HostCatalog(_store);
        var host = hosts.Add(new Host { Label = "h", Address = "10.0.0.1", User = "alice" });
        var templates = WorkspaceTemplateService.BuildWorkspaceLayoutGroups(new WorkspaceTemplate { Layout = WorkspaceLayout.Tabs }, [new ProbeSession("x")]);
        Assert.HasCount(1, templates);
        Assert.AreEqual(TerminalPaneLayout.Grid, WorkspaceTemplateService.WorkspacePaneLayout(WorkspaceLayout.Grid));
        var autofill = new AutofillCatalog(_store);
        autofill.Add(new AutofillRule { Name = "rule", Pattern = "password", Action = AutofillActionKind.Text, Text = "secret" });
        var resolved = AutofillResolver.Resolve(autofill, new IdentityCatalog(_store), null,
            new AutofillMatchInput("Enter password:"));
        Assert.IsTrue(resolved.Any(c => c.Value == "secret"));
    }

    private static void WaitUntil(Func<bool> condition, int timeoutMs = 3000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && sw.ElapsedMilliseconds < timeoutMs) Thread.Sleep(10);
        Assert.IsTrue(condition(), "condition timed out");
    }

    private static string FindRepoRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "Attoy.slnx"))) return current.FullName;
            current = current.Parent;
        }
        return Environment.CurrentDirectory;
    }
}
