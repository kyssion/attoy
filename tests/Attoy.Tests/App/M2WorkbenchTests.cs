using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.Core.Hosts;
using Attoy.Core.Settings;
using Attoy.Infrastructure.Storage;

namespace Attoy.Tests.App;

[TestClass]
public sealed class QuickConnectParserTests
{
    [TestMethod]
    public void Parses_ssh_urls_and_user_host_shortcuts()
    {
        Assert.IsTrue(QuickConnectParser.TryParse("ssh://alice@example.com:2222", out var host));
        Assert.AreEqual("alice", host.User);
        Assert.AreEqual("example.com", host.Address);
        Assert.AreEqual(2222, host.Port);
        Assert.AreEqual(HostProtocol.Ssh, host.Protocol);

        Assert.IsTrue(QuickConnectParser.TryParse("bob@host.test", out var bare));
        Assert.AreEqual("bob", bare.User);
        Assert.AreEqual("host.test", bare.Address);
        Assert.AreEqual(22, bare.Port);

        Assert.IsTrue(QuickConnectParser.TryParse("ssh://example.com", out var noUser));
        Assert.IsFalse(string.IsNullOrWhiteSpace(noUser.User));
        Assert.AreEqual(22, noUser.Port);

        Assert.IsTrue(QuickConnectParser.TryParse("u@[2001:db8::1]:2200", out var ipv6));
        Assert.AreEqual("2001:db8::1", ipv6.Address);
        Assert.AreEqual(2200, ipv6.Port);
    }

    [TestMethod]
    public void Rejects_invalid_or_non_ssh_input()
    {
        Assert.IsFalse(QuickConnectParser.TryParse("", out _));
        Assert.IsFalse(QuickConnectParser.TryParse("just-a-host", out _));
        Assert.IsFalse(QuickConnectParser.TryParse("ssh -p 22 user@host", out _));
        Assert.IsFalse(QuickConnectParser.TryParse("user@host:notaport", out _));
        Assert.IsFalse(QuickConnectParser.TryParse("http://example.com", out _));
        Assert.IsFalse(QuickConnectParser.TryParse("@host", out _));
    }
}

[TestClass]
public sealed class CommandPaletteTests
{
    private string _dir = null!;
    private ConfigStore _store = null!;
    private SettingsService _settings = null!;
    private HostCatalog _hosts = null!;
    private AppServices _services = null!;
    private MainWindowViewModel _vm = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-m2-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _store = ConfigStore.Open(Path.Combine(_dir, "config.db"));
        _settings = new SettingsService(_store);
        _hosts = new HostCatalog(_store);
        _services = new AppServices(_store, _settings, _hosts, _dir);
        _hosts.Add(new Host { Label = "prod-web", Address = "10.0.0.8", Port = 22, User = "deploy" });
        _vm = new MainWindowViewModel(_services);
    }

    [TestCleanup]
    public void Cleanup()
    {
        _vm.Dispose();
        _store.Dispose();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public void Palette_lists_pages_commands_hosts_and_executes_selection()
    {
        _vm.OpenCommandPalette();
        Assert.IsTrue(_vm.IsCommandPaletteOpen);
        Assert.IsNotEmpty(_vm.FilteredPaletteItems);
        Assert.IsNotNull(_vm.SelectedPaletteItem);
        Assert.IsTrue(_vm.FilteredPaletteItems.Any(item => item.Title == "前往：设置" && item.Kind == "页面"));
        Assert.IsTrue(_vm.FilteredPaletteItems.Any(item => item.Title.Contains("prod-web") && item.Kind == "主机"));
        Assert.IsTrue(_vm.FilteredPaletteItems.Any(item => item.Title == "新建本地终端"));

        _vm.CommandPaletteQuery = "设置";
        Assert.IsTrue(_vm.FilteredPaletteItems.Any(item => item.Title == "前往：设置"));
        Assert.IsFalse(_vm.FilteredPaletteItems.Any(item => item.Kind == "主机"));
        _vm.SelectedPaletteItem = _vm.FilteredPaletteItems.First(item => item.Title == "前往：设置");
        _vm.ExecuteSelectedPaletteItem();
        Assert.IsFalse(_vm.IsCommandPaletteOpen);
        Assert.AreEqual("设置", _vm.CurrentPage.Title);
    }

    [TestMethod]
    public void Palette_quick_connect_accepts_ssh_url_and_escape_state_is_clean()
    {
        _vm.OpenCommandPalette();
        _vm.CommandPaletteQuery = "ssh://alice@example.com:2222";
        Assert.IsTrue(_vm.FilteredPaletteItems.Any(item => item.Kind == "快速连接" && item.Title.Contains("alice@example.com:2222")));
        _vm.SelectedPaletteItem = _vm.FilteredPaletteItems.First(item => item.Kind == "快速连接");
        Assert.IsNotNull(_vm.SelectedPaletteItem);

        _vm.CloseCommandPalette();
        Assert.IsFalse(_vm.IsCommandPaletteOpen);
        Assert.IsEmpty(_vm.FilteredPaletteItems);
        Assert.IsNull(_vm.SelectedPaletteItem);
        Assert.AreEqual(string.Empty, _vm.CommandPaletteQuery);
    }

    [TestMethod]
    public void Palette_moves_selection_with_bounds()
    {
        _vm.OpenCommandPalette();
        _vm.CommandPaletteQuery = "终端";
        var count = _vm.FilteredPaletteItems.Count;
        Assert.IsGreaterThanOrEqualTo(1, count);
        _vm.MovePaletteSelection(-1);
        Assert.AreSame(_vm.FilteredPaletteItems[0], _vm.SelectedPaletteItem);
        _vm.MovePaletteSelection(100);
        Assert.AreSame(_vm.FilteredPaletteItems[^1], _vm.SelectedPaletteItem);
    }

    [TestMethod]
    public void New_local_terminal_shortcut_selects_workspace_and_adds_tab()
    {
        _vm.NewLocalTerminalShortcut();
        Assert.AreEqual("终端", _vm.CurrentPage.Title);
        var workspace = (TerminalWorkspaceViewModel)_vm.CurrentPage;
        Assert.HasCount(1, workspace.Tabs);
        Assert.IsNotNull(workspace.SelectedSession);
    }

    [TestMethod]
    public void Terminal_defaults_reset_restores_registered_values()
    {
        _settings.Set("terminal_font_size", 20);
        _settings.Set("terminal_copy_on_select", true);
        _settings.Set("terminal_clipboard", "allow");
        _settings.Set("terminal_scheme_dark", "dracula");
        var settingsPage = new SettingsPageViewModel(_settings, _ => { });
        var changed = 0;
        settingsPage.TerminalPreferencesChanged += () => changed++;
        settingsPage.ResetTerminalDefaultsCommand.Execute(null);
        Assert.AreEqual(13, _settings.GetInt("terminal_font_size"));
        Assert.IsFalse(_settings.GetBool("terminal_copy_on_select"));
        Assert.AreEqual("ask", _settings.GetString("terminal_clipboard"));
        Assert.AreEqual(string.Empty, _settings.GetString("terminal_scheme_dark"));
        Assert.AreEqual(13, settingsPage.SelectedFontSize.Value);
        Assert.AreEqual("ask", settingsPage.SelectedClipboardPolicy.Value);
        Assert.AreEqual(1, changed);
    }
}

[TestClass]
public sealed class NewTabPickerTests
{
    [TestMethod]
    public void Picker_groups_hosts_lists_shells_and_quick_connects_urls()
    {
        var dir = Path.Combine(Path.GetTempPath(), "attoy-picker-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            using var store = ConfigStore.Open(Path.Combine(dir, "config.db"));
            var hosts = new HostCatalog(store);
            hosts.Add(new Host { Label = "zeta-web", Address = "10.0.0.2", Port = 22, User = "u", Group = "prod" });
            hosts.Add(new Host { Label = "alpha-db", Address = "10.0.0.1", Port = 2222, User = "d", Group = "prod" });
            var shells = new List<Attoy.Protocols.Local.LocalShellInfo>
            {
                new("bash", "Bash", "/bin/bash", ["-l"]),
            };
            var vm = new NewTabPickerViewModel(hosts, shells);
            Assert.IsTrue(vm.FilteredEntries.Any(e => e.Title == "zeta-web" && e.Subtitle.Contains("prod")));
            Assert.IsTrue(vm.FilteredEntries.Any(e => e.Kind == "本地 Shell" && e.Title == "Bash"));
            Assert.IsTrue(vm.FilteredEntries.Any(e => e.Kind == "主机"));

            vm.SearchQuery = "ssh://alice@example.com:2200";
            Assert.AreEqual("快速连接", vm.FilteredEntries[0].Kind);
            var selection = vm.Confirm();
            Assert.IsNotNull(selection);
            Assert.AreEqual("alice", selection!.QuickHost!.User);
            Assert.AreEqual(2200, selection.QuickHost.Port);

            vm.SearchQuery = "prod";
            Assert.IsTrue(vm.FilteredEntries.All(e => e.Kind == "主机"));
            Assert.HasCount(2, vm.FilteredEntries);
            vm.SelectedEntry = vm.FilteredEntries.First(e => e.Title == "alpha-db");
            Assert.AreEqual("主机", vm.Confirm()!.Host!.Label == "alpha-db" ? "主机" : "");
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }
}

[TestClass]
public sealed class SessionRestoreAndNotificationTests
{
    private sealed class FakeSession : Attoy.App.ViewModels.TerminalSessionViewModel
    {
        private readonly string _baseTitle;
        public FakeSession(string title) => _baseTitle = title;
        public override string Title => string.IsNullOrWhiteSpace(CustomTitle) ? _baseTitle : CustomTitle!;
        public override string Subtitle => "fake";
        public bool Started { get; private set; }
        public List<byte[]> Inputs { get; } = [];
        public override Task StartAsync() { Started = true; return Task.CompletedTask; }
        public override Task SendInputAsync(byte[] data) { Inputs.Add(data); return Task.CompletedTask; }
        public override void Resize(int columns, int rows) { }
        public override void Close() { }
        public override TerminalSessionViewModel DuplicateSession() => new FakeSession(_baseTitle);
        public void Ring() => Engine.Feed("\a"u8.ToArray());
    }

    private sealed class FakeNotifier : ISystemNotifier
    {
        public List<(string Title, string Body)> Messages { get; } = [];
        public void Notify(string title, string body) => Messages.Add((title, body));
    }

    private sealed class FakeTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 24, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private string _dir = null!;
    private ConfigStore _store = null!;
    private AppServices _services = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-m2-restore-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _store = ConfigStore.Open(Path.Combine(_dir, "config.db"));
        _services = new AppServices(_store, new SettingsService(_store), new HostCatalog(_store), _dir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        Localization.SetCurrentLanguage("zh-CN");
        _store.Dispose();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public void Session_state_store_round_trips_and_clears()
    {
        var store = _services.SessionState;
        Assert.IsNull(store.Load());
        var state = new SessionState(
            [new SessionTabState([new SessionPaneState("local", Directory: "/tmp", Title: "shell")], 0, "blue", true, "Rows", true)],
            0);
        store.Save(state);
        var loaded = store.Load();
        Assert.IsNotNull(loaded);
        Assert.AreEqual(0, loaded!.SelectedIndex);
        Assert.HasCount(1, loaded.Tabs);
        Assert.AreEqual("blue", loaded.Tabs[0].ColorTag);
        Assert.IsTrue(loaded.Tabs[0].IsLocked);
        Assert.AreEqual("Rows", loaded.Tabs[0].SplitOrientation);
        Assert.AreEqual("/tmp", loaded.Tabs[0].Panes[0].Directory);
        store.Clear();
        Assert.IsNull(store.Load());
    }

    [TestMethod]
    public async Task Main_view_model_restores_tabs_panes_selection_and_styles_with_factory()
    {
        var notifier = new FakeNotifier();
        using var vm = new MainWindowViewModel(_services, notifier: notifier);
        var state = new SessionState(
            [
                new SessionTabState(
                    [new SessionPaneState("local", Title: "first"), new SessionPaneState("local", Title: "second")],
                    1, "green", true, "Rows", true),
                new SessionTabState([new SessionPaneState("local", Title: "other")]),
            ],
            0);
        var created = 0;
        var restored = await vm.ApplySessionStateAsync(state, pane =>
        {
            created++;
            return new FakeSession(pane.Title ?? "fake");
        });
        Assert.AreEqual(2, restored);
        Assert.AreEqual(3, created);
        Assert.HasCount(2, vm.Workspace.Tabs);
        var first = vm.Workspace.Tabs[0];
        Assert.HasCount(2, first.Panes);
        Assert.AreEqual(1, first.Panes.IndexOf(first.ActivePane!));
        Assert.AreEqual("green", first.ColorTag);
        Assert.IsTrue(first.IsLocked);
        Assert.IsTrue(first.IsMaximized);
        Assert.AreEqual(Attoy.App.ViewModels.SplitOrientation.Rows, first.SplitOrientation);
        Assert.AreSame(first, vm.Workspace.SelectedTab);
        Assert.AreEqual("second", first.ActiveSession!.Title);
        Assert.IsTrue(first.Panes.All(p => ((FakeSession)p.Session).Started));
    }

    [TestMethod]
    public void Workspace_captures_local_tabs_and_split_panes()
    {
        using var vm = new MainWindowViewModel(_services);
        var local = new Attoy.App.ViewModels.LocalTerminalViewModel(
            TerminalPreferences.Default,
            new Attoy.App.Services.AppLaunchOptions { Directory = _dir, LocalShell = "bash" });
        local.Rename("my-shell");
        var tab = vm.Workspace.AddTab(local);
        vm.Workspace.SplitSelected(Attoy.App.ViewModels.SplitOrientation.Rows);
        vm.Workspace.SetTabColor(tab, "purple");
        vm.Workspace.SetTabLocked(tab, true);
        var captured = vm.Workspace.CaptureSessionState();
        Assert.HasCount(1, captured.Tabs);
        Assert.HasCount(2, captured.Tabs[0].Panes);
        Assert.AreEqual("my-shell", captured.Tabs[0].Panes[0].Title);
        Assert.AreEqual("bash", captured.Tabs[0].Panes[0].ShellId);
        Assert.AreEqual(_dir, captured.Tabs[0].Panes[0].Directory);
        Assert.AreEqual("purple", captured.Tabs[0].ColorTag);
        Assert.IsTrue(captured.Tabs[0].IsLocked);
        Assert.AreEqual("Rows", captured.Tabs[0].SplitOrientation);
    }

    [TestMethod]
    public void Bell_sets_tab_alert_notifies_with_rate_limit_and_selection_clears()
    {
        var clock = new FakeTime();
        var notifier = new FakeNotifier();
        using var vm = new MainWindowViewModel(_services, notifier: notifier, time: clock);
        var sessionA = new FakeSession("A");
        var sessionB = new FakeSession("B");
        var tabA = vm.Workspace.AddTab(sessionA);
        var tabB = vm.Workspace.AddTab(sessionB);
        vm.Workspace.SelectedTab = tabA;

        sessionB.Ring();
        Assert.IsTrue(tabB.HasBellAlert);
        Assert.IsTrue(tabB.IsBellVisible);
        Assert.HasCount(1, notifier.Messages);
        StringAssert.Contains(vm.LastNotificationText, "B");

        // Same session within 2 seconds is throttled.
        sessionB.Ring();
        Assert.HasCount(1, notifier.Messages);
        clock.Now = clock.Now.AddSeconds(2);
        sessionB.Ring();
        Assert.HasCount(2, notifier.Messages);

        vm.Workspace.SelectedTab = tabB;
        Assert.IsFalse(tabB.HasBellAlert);

        // Disabling bell notifications suppresses both in-app and system notifications.
        _services.Settings.Set("bell_notifications", false);
        clock.Now = clock.Now.AddSeconds(5);
        sessionA.Ring();
        Assert.HasCount(2, notifier.Messages);
        Assert.IsFalse(tabA.HasBellAlert);
    }

    [TestMethod]
    public async Task Broadcast_routes_input_to_all_panes_and_pane_rename_updates_tab()
    {
        using var vm = new MainWindowViewModel(_services);
        var a = new FakeSession("A");
        var b = new FakeSession("B");
        vm.Workspace.AddTab(a);
        var tab = vm.Workspace.SelectedTab!;
        vm.Workspace.SplitSelected(Attoy.App.ViewModels.SplitOrientation.Columns);
        Assert.HasCount(2, tab.Panes);
        b = (FakeSession)tab.Panes[1].Session;
        await a.SendRoutedInputAsync("one"u8.ToArray());
        Assert.HasCount(0, b.Inputs);
        vm.Workspace.IsBroadcastInput = true;
        await a.SendRoutedInputAsync("two"u8.ToArray());
        Assert.HasCount(2, a.Inputs);
        Assert.HasCount(1, b.Inputs);
        CollectionAssert.AreEqual("two"u8.ToArray(), a.Inputs[1]);
        CollectionAssert.AreEqual("two"u8.ToArray(), b.Inputs[0]);
        vm.Workspace.RenamePane(tab, tab.Panes[1], "right pane");
        Assert.AreEqual("right pane", tab.Panes[1].Title);
        Assert.AreEqual("right pane", b.Title);
    }

    [TestMethod]
    public void Locked_tab_blocks_close_and_bulk_close_skips_locked_tabs()
    {
        using var vm = new MainWindowViewModel(_services);
        var tabA = vm.Workspace.AddTab(new FakeSession("A"));
        var tabB = vm.Workspace.AddTab(new FakeSession("B"));
        var tabC = vm.Workspace.AddTab(new FakeSession("C"));
        vm.Workspace.SetTabLocked(tabC, true);
        var blocked = false;
        vm.Workspace.CloseBlocked += _ => blocked = true;
        vm.Workspace.RequestCloseTab(tabC);
        Assert.IsTrue(blocked);
        Assert.HasCount(3, vm.Workspace.Tabs);

        Assert.AreEqual(1, vm.Workspace.CloseTabsToRight(tabA));
        Assert.HasCount(2, vm.Workspace.Tabs);
        CollectionAssert.Contains(vm.Workspace.Tabs.ToList(), tabA);
        CollectionAssert.Contains(vm.Workspace.Tabs.ToList(), tabC);

        vm.Workspace.SetTabLocked(tabA, true);
        vm.Workspace.SelectTab(tabC);
        Assert.AreEqual(0, vm.Workspace.CloseOtherTabs(tabC));
        Assert.HasCount(2, vm.Workspace.Tabs);
        vm.Workspace.SetTabColor(tabC, "red");
        Assert.AreEqual("red", tabC.ColorTag);
        vm.Workspace.MoveTabTo(tabA, 1);
        Assert.AreSame(tabC, vm.Workspace.Tabs[0]);
        Assert.AreSame(tabA, vm.Workspace.Tabs[1]);
    }
}

[TestClass]
[DoNotParallelize]
public sealed class SettingsCenterTests
{
    private string _dir = null!;
    private ConfigStore _store = null!;
    private SettingsService _settings = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-m2-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _store = ConfigStore.Open(Path.Combine(_dir, "config.db"));
        _settings = new SettingsService(_store);
    }

    [TestCleanup]
    public void Cleanup()
    {
        Localization.SetCurrentLanguage("zh-CN");
        _store.Dispose();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public void Categories_and_search_find_and_select_matching_settings_group()
    {
        var vm = new SettingsPageViewModel(_settings, _ => { });
        Assert.HasCount(13, vm.Categories);
        Assert.IsTrue(vm.IsGeneralCategory);
        Assert.HasCount(4, vm.TerminalSubpageOptions);
        vm.SelectCategoryCommand.Execute(vm.Categories.First(c => c.Id == "appearance"));
        Assert.IsTrue(vm.IsAppearanceCategory);
        vm.SelectCategoryCommand.Execute(vm.Categories.First(c => c.Id == "terminal"));
        Assert.IsTrue(vm.IsTerminalDisplay);
        vm.SelectTerminalSubpageCommand.Execute(vm.TerminalSubpageOptions.First(o => o.Value == "shell"));
        Assert.IsTrue(vm.IsTerminalShell);
        vm.SelectTerminalSubpageCommand.Execute(vm.TerminalSubpageOptions.First(o => o.Value == "input"));
        Assert.IsTrue(vm.IsTerminalInput);
        vm.SearchQuery = "应用锁";
        Assert.AreEqual("security", vm.SelectedCategory!.Id);
        Assert.IsTrue(vm.IsSecurityCategory);
        StringAssert.Contains(vm.SearchStatus, "安全与密钥");
        vm.SearchQuery = "字体";
        Assert.AreEqual("terminal", vm.SelectedCategory!.Id);
        Assert.IsTrue(vm.IsTerminalCategory);
        vm.SearchQuery = "更新";
        Assert.AreEqual("updates", vm.SelectedCategory!.Id);
        vm.SearchQuery = "完全不存在的内容";
        Assert.IsEmpty(vm.FilteredCategories);
        StringAssert.Contains(vm.SearchStatus, "没有匹配");
        vm.SearchQuery = string.Empty;
        Assert.HasCount(13, vm.FilteredCategories);
        vm.SearchQuery = "MCP";
        Assert.AreEqual("mcp", vm.SelectedCategory!.Id);
        Assert.IsTrue(vm.HasCategoryDescription);
    }

    [TestMethod]
    public void Connection_file_notification_and_update_controls_persist()
    {
        var vm = new SettingsPageViewModel(_settings, _ => { });
        vm.ConnectionTimeoutText = "42";
        vm.ConnectionKeepAliveText = "90";
        vm.SelectedReconnect = vm.ReconnectOptions.First(o => o.Value == "ask");
        vm.OutboundProxyProfile = "proxy_office";
        vm.SelectedParallel = vm.ParallelOptions.First(o => o.Value == 4);
        vm.SftpKeepTimes = false;
        vm.SftpFollow = false;
        vm.SftpCompressFolders = true;
        vm.SftpTerminalFollow = true;
        vm.SftpPanelWidthText = "520";
        vm.NotificationsEnabled = false;
        vm.BellNotifications = false;
        vm.SessionRestore = false;
        vm.TrayEnabled = false;
        vm.CloseToTray = true;
        vm.GlobalHotkey = "CmdOrCtrl+Alt+B";
        vm.SelectedUpdateChannel = vm.UpdateChannelOptions.First(o => o.Value == "beta");
        vm.UpdateAutoCheck = false;
        vm.SelectedLanguage = vm.LanguageOptions.First(o => o.Value == "en");

        Assert.AreEqual(42, _settings.GetInt("connection_timeout_seconds"));
        Assert.AreEqual(90, _settings.GetInt("connection_keepalive_seconds"));
        Assert.AreEqual("ask", _settings.GetString("connection_reconnect"));
        Assert.AreEqual("proxy_office", _settings.GetString("outbound_proxy_profile"));
        Assert.AreEqual(4, _settings.GetInt("sftp_parallel"));
        Assert.AreEqual("off", _settings.GetString("sftp_keep_times"));
        Assert.AreEqual("off", _settings.GetString("sftp_follow"));
        Assert.IsTrue(_settings.GetBool("sftp_compress_folders"));
        Assert.IsTrue(_settings.GetBool("sftp_terminal_follow"));
        Assert.AreEqual(520, _settings.GetInt("sftp_panel_width"));
        Assert.IsFalse(_settings.GetBool("notifications_enabled"));
        Assert.IsFalse(_settings.GetBool("bell_notifications"));
        Assert.IsFalse(_settings.GetBool("session_restore"));
        Assert.IsFalse(_settings.GetBool("tray_enabled"));
        Assert.IsTrue(_settings.GetBool("close_to_tray"));
        Assert.AreEqual("CmdOrCtrl+Alt+B", _settings.GetString("global_hotkey_show"));
        Assert.AreEqual("beta", _settings.GetString("update_channel"));
        Assert.IsFalse(_settings.GetBool("update_auto_check"));
        Assert.AreEqual("en", _settings.GetString("language"));
    }

    [TestMethod]
    public void Full_reset_restores_every_registered_setting_and_refreshes_controls()
    {
        _settings.Set("theme", "dark");
        _settings.Set("terminal_font_size", 22);
        _settings.Set("connection_timeout_seconds", 99);
        _settings.Set("sftp_parallel", 4);
        _settings.Set("notifications_enabled", false);
        _settings.Set("session_restore", false);
        _settings.Set("close_to_tray", true);
        _settings.Set("window_width", 1600);
        _settings.Set("window_x", 320);
        var appliedThemes = new List<string>();
        var vm = new SettingsPageViewModel(_settings, appliedThemes.Add);
        var terminalChanged = 0;
        var allReset = 0;
        vm.TerminalPreferencesChanged += () => terminalChanged++;
        vm.SettingsResetAll += () => allReset++;
        Assert.IsFalse(vm.IsResetAllConfirming);
        vm.RequestResetAllCommand.Execute(null);
        Assert.IsTrue(vm.IsResetAllConfirming);
        vm.ConfirmResetAllCommand.Execute(null);
        Assert.IsFalse(vm.IsResetAllConfirming);
        Assert.AreEqual(1, terminalChanged);
        Assert.AreEqual(1, allReset);
        Assert.AreEqual("system", appliedThemes.Last());
        Assert.AreEqual("system", _settings.GetString("theme"));
        Assert.AreEqual(13, _settings.GetInt("terminal_font_size"));
        Assert.AreEqual(15, _settings.GetInt("connection_timeout_seconds"));
        Assert.AreEqual(2, _settings.GetInt("sftp_parallel"));
        Assert.IsTrue(_settings.GetBool("notifications_enabled"));
        Assert.IsTrue(_settings.GetBool("session_restore"));
        Assert.IsFalse(_settings.GetBool("close_to_tray"));
        Assert.AreEqual(1180, _settings.GetInt("window_width"));
        Assert.AreEqual(0, _settings.GetInt("window_x"));
        Assert.AreEqual("system", vm.SelectedTheme.Value);
        Assert.AreEqual(13, vm.SelectedFontSize.Value);
    }

    [TestMethod]
    public void Reset_current_category_only_resets_that_category()
    {
        _settings.Set("theme", "dark");
        _settings.Set("terminal_font_size", 22);
        _settings.Set("connection_timeout_seconds", 77);
        _settings.Set("sftp_parallel", 4);
        _settings.Set("tab_orientation", "vertical");
        var vm = new SettingsPageViewModel(_settings, _ => { });
        vm.SelectCategoryCommand.Execute(vm.Categories.First(c => c.Id == "terminal"));
        vm.ResetCurrentCategory();
        Assert.AreEqual(13, _settings.GetInt("terminal_font_size"));
        Assert.AreEqual("dark", _settings.GetString("theme"));
        Assert.AreEqual(77, _settings.GetInt("connection_timeout_seconds"));
        Assert.AreEqual(4, _settings.GetInt("sftp_parallel"));
        StringAssert.Contains(vm.StatusMessage, "终端");
        vm.SelectCategoryCommand.Execute(vm.Categories.First(c => c.Id == "appearance"));
        vm.ResetCurrentCategory();
        Assert.AreEqual("system", _settings.GetString("theme"));
        Assert.AreEqual("horizontal", _settings.GetString("tab_orientation"));
    }

    [TestMethod]
    public void Language_switch_localizes_navigation_and_categories()
    {
        var hosts = new HostCatalog(_store);
        hosts.Add(new Host { Label = "h", Address = "10.0.0.1", Port = 22, User = "u" });
        var services = new AppServices(_store, _settings, hosts, _dir);
        using var main = new MainWindowViewModel(services);
        Assert.AreEqual("主机", main.NavItems.First(i => i.Id == "hosts").Title);
        Assert.AreEqual("设置", main.NavItems.First(i => i.Id == "settings").Title);
        main.SelectCommand.Execute("settings");
        var settingsPage = (Attoy.App.ViewModels.SettingsPageViewModel)main.CurrentPage;
        settingsPage.SelectedLanguage = settingsPage.LanguageOptions.First(o => o.Value == "en");
        Assert.AreEqual("Hosts", main.NavItems.First(i => i.Id == "hosts").Title);
        Assert.AreEqual("Settings", main.NavItems.First(i => i.Id == "settings").Title);
        Assert.AreEqual("Settings", main.CurrentPageTitle);
        Assert.IsTrue(settingsPage.Categories.Any(c => c.Title == "General"));
        settingsPage.SelectedLanguage = settingsPage.LanguageOptions.First(o => o.Value == "zh-TW");
        Assert.AreEqual("主機", main.NavItems.First(i => i.Id == "hosts").Title);
        Assert.IsTrue(settingsPage.Categories.Any(c => c.Title == "一般"));
    }

}

[TestClass]
public sealed class WorkspaceTabSettingsTests
{
    private sealed class FakeSession : Attoy.App.ViewModels.TerminalSessionViewModel
    {
        public override string Title => "fake";
        public override string Subtitle => "fake";
        public override Task StartAsync() => Task.CompletedTask;
        public override Task SendInputAsync(byte[] data) => Task.CompletedTask;
        public override void Resize(int columns, int rows) { }
        public override void Close() { }
    }

    [TestMethod]
    public void Tab_settings_indices_limit_ratios_and_move_to_new_window_work()
    {
        var workspace = new TerminalWorkspaceViewModel();
        workspace.ApplyTabSettings(3, true, "none", "vertical");
        Assert.AreEqual(3, workspace.MaxTabs);
        Assert.IsTrue(workspace.HoverSwitchTabs);
        Assert.AreEqual("none", workspace.DoubleClickAction);
        Assert.AreEqual("Vertical", workspace.TabStripOrientation);

        var tabA = workspace.AddTab(new Attoy.App.ViewModels.LocalTerminalViewModel());
        var tabB = workspace.AddTab(new Attoy.App.ViewModels.LocalTerminalViewModel());
        Assert.AreEqual("1", tabA.IndexLabel);
        Assert.AreEqual("2", tabB.IndexLabel);
        tabA.ColumnRatio = 0.3;
        tabA.RowRatio = 0.7;
        var tabC = workspace.AddTab(new Attoy.App.ViewModels.LocalTerminalViewModel());
        Assert.AreEqual("3", tabC.IndexLabel);
        Assert.IsFalse(workspace.CanAddTab);
        var limitHits = 0;
        workspace.TabLimitReached += () => limitHits++;
        workspace.NewLocalTabCommand.Execute(null);
        workspace.DuplicateSelectedTabCommand.Execute(null);
        Assert.AreEqual(2, limitHits);
        Assert.HasCount(3, workspace.Tabs);

        workspace.MoveTabTo(tabA, 2);
        Assert.AreEqual("3", tabA.IndexLabel);
        var captured = workspace.CaptureSessionState();
        Assert.AreEqual(0.3, captured.Tabs[2].ColumnRatio);
        Assert.AreEqual(0.7, captured.Tabs[2].RowRatio);

        workspace.SelectTab(tabB);
        Attoy.App.Services.SessionTabState? moved = null;
        workspace.MoveTabToNewWindowRequested += state => moved = state;
        workspace.RequestMoveTabToNewWindow(tabB);
        Assert.IsNotNull(moved);
        Assert.HasCount(2, workspace.Tabs);
        CollectionAssert.DoesNotContain(workspace.Tabs.ToList(), tabB);

        workspace.SetTabLocked(tabA, true);
        var blocked = 0;
        workspace.CloseBlocked += _ => blocked++;
        workspace.RequestMoveTabToNewWindow(tabA);
        Assert.AreEqual(1, blocked);
        Assert.HasCount(2, workspace.Tabs);

        var restoredWorkspace = new TerminalWorkspaceViewModel();
        var restored = restoredWorkspace.RestoreTab([new Attoy.App.ViewModels.LocalTerminalViewModel()], 0, Attoy.App.ViewModels.SplitOrientation.Columns,
            false, null, false, true, 0.25, 0.75);
        Assert.AreEqual(0.25, restored.ColumnRatio);
        Assert.AreEqual(0.75, restored.RowRatio);
        Assert.AreEqual("1", restored.IndexLabel);
    }
}
