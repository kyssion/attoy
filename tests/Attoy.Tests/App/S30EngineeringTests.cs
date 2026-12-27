using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.App.Views;
using Attoy.Core.Hosts;
using Attoy.Core.Records;
using Attoy.Core.Settings;
using Attoy.Infrastructure.Logging;
using Attoy.Infrastructure.Storage;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Themes.Fluent;

namespace Attoy.Tests.App;

[TestClass]
public sealed class LocalizationResourceTests
{
    [TestMethod]
    public void Embedded_resources_have_key_parity_and_expected_translations()
    {
        var en = Localization.Keys("en").OrderBy(k => k).ToList();
        var zhCn = Localization.Keys("zh-CN").OrderBy(k => k).ToList();
        var zhTw = Localization.Keys("zh-TW").OrderBy(k => k).ToList();
        CollectionAssert.AreEqual(en, zhCn);
        CollectionAssert.AreEqual(en, zhTw);
        Assert.IsGreaterThanOrEqualTo(15, en.Count);
        Assert.AreEqual("Workspaces", Localization.T("en", "workspaces.title", "fallback"));
        Assert.AreEqual("工作区", Localization.T("zh-CN", "workspaces.title", "fallback"));
        Assert.AreEqual("工作區", Localization.T("zh-TW", "workspaces.title", "fallback"));
        Assert.DoesNotContain("common.unavailable", en);
        Assert.DoesNotContain("settings.backup_sync.unavailable", en);
        Assert.DoesNotContain("settings.mcp.unavailable", en);
    }
}

[TestClass]
public sealed class SettingsCategoryDescriptionTests
{
    private string _dir = null!;
    private ConfigStore _store = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-settings-category-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _store = ConfigStore.Open(Path.Combine(_dir, "config.db"));
    }

    [TestCleanup]
    public void Cleanup()
    {
        _store.Dispose();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public void Implemented_categories_describe_current_state_without_roadmap_labels()
    {
        var vm = new SettingsPageViewModel(new SettingsService(_store), _ => { });
        var backup = vm.Categories.Single(c => c.Id == "backup-sync");
        var mcp = vm.Categories.Single(c => c.Id == "mcp");

        vm.SelectCategoryCommand.Execute(mcp);
        StringAssert.Contains(vm.CurrentCategoryDescription, "MCP");
        StringAssert.Contains(vm.CurrentCategoryDescription, "mcp-serve");
        Assert.IsFalse(vm.CurrentCategoryDescription.Contains("S3-", StringComparison.Ordinal));

        vm.SelectCategoryCommand.Execute(backup);
        StringAssert.Contains(vm.CurrentCategoryDescription, "WebDAV");
        StringAssert.Contains(vm.CurrentCategoryDescription, "尚未实现");
        Assert.IsFalse(vm.CurrentCategoryDescription.Contains("S3-", StringComparison.Ordinal));
    }
}

[TestClass]
public sealed class McpSettingsTests
{
    private string _dir = null!;
    private ConfigStore _store = null!;
    private SettingsService _settings = null!;
    private Attoy.Security.VaultStore _vault = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-s32-mcp-ui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _store = ConfigStore.Open(Path.Combine(_dir, "config.db"));
        _settings = new SettingsService(_store);
        _vault = Attoy.Security.VaultStore.OpenOrCreate(Path.Combine(_dir, "vault.json"), new Attoy.Security.MemoryKeyStore());
    }

    [TestCleanup]
    public void Cleanup()
    {
        _store.Dispose();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public void Mcp_settings_save_validation_vault_token_and_event()
    {
        var vm = new SettingsPageViewModel(_settings, _ => { }, _vault, store: _store) { DataDirectory = _dir };
        var changed = 0;
        vm.McpSettingsChanged += () => changed++;
        vm.McpEnabled = true;
        vm.McpHost = "127.0.0.1";
        vm.McpPortText = "17999";
        vm.SelectedMcpAccess = vm.McpAccessOptions.Single(o => o.Value == "ask");
        vm.McpToken = "mcp-token-1234567890";
        vm.SaveMcpSettingsCommand.Execute(null);
        StringAssert.Contains(vm.McpStatusMessage, "已保存");
        Assert.AreEqual(1, changed);
        Assert.IsTrue(_settings.GetBool("mcp_enabled"));
        Assert.AreEqual(17999, _settings.GetInt("mcp_port"));
        Assert.AreEqual("ask", _settings.GetString("mcp_access"));
        Assert.AreEqual("mcp-token-1234567890", _vault.GetSecret("mcp:token"));
        Assert.AreEqual(string.Empty, vm.McpToken);

        vm.McpPortText = "0";
        vm.SaveMcpSettingsCommand.Execute(null);
        StringAssert.Contains(vm.McpStatusMessage, "端口");

        vm.McpPortText = "17890";
        vm.McpAllowRemote = true;
        vm.McpToken = "short";
        vm.SaveMcpSettingsCommand.Execute(null);
        StringAssert.Contains(vm.McpStatusMessage, "16");
    }

    [TestMethod]
    public void Mcp_preset_render_updates_with_endpoint_and_token()
    {
        var vm = new SettingsPageViewModel(_settings, _ => { }, _vault, store: _store) { DataDirectory = _dir };
        vm.SelectedMcpPreset = vm.McpClientPresets.Single(p => p.Id == "claude");
        vm.McpHost = "127.0.0.1";
        vm.McpPortText = "18001";
        vm.McpToken = "preset-token-123";
        StringAssert.Contains(vm.McpPresetConfig, "http://127.0.0.1:18001/mcp");
        StringAssert.Contains(vm.McpPresetConfig, "Bearer preset-token-123");
        StringAssert.Contains(vm.McpPresetConfig, "mcpServers");
        vm.SelectedMcpPreset = vm.McpClientPresets.Single(p => p.Id == "codex");
        StringAssert.Contains(vm.McpPresetConfig, "[mcp_servers.attoy]");
    }

    [TestMethod]
    public void Mcp_named_tokens_can_be_created_listed_and_revoked()
    {
        var tokens = new Attoy.Mcp.McpTokenStore(Path.Combine(_dir, "mcp-tokens.json"));
        var vm = new SettingsPageViewModel(_settings, _ => { }, _vault, store: _store, mcpTokens: tokens) { DataDirectory = _dir };
        vm.McpTokenName = "remote";
        vm.SelectedMcpNamedTokenAccess = vm.McpAccessOptions.Single(o => o.Value == "ask");
        vm.CreateMcpNamedTokenCommand.Execute(null);
        Assert.IsFalse(string.IsNullOrEmpty(vm.McpNewToken));
        Assert.HasCount(1, vm.McpNamedTokens);
        Assert.AreEqual("remote", vm.McpNamedTokens[0].Name);
        Assert.IsNotNull(tokens.Authenticate(vm.McpNewToken));
        vm.SelectedMcpNamedToken = vm.McpNamedTokens[0];
        vm.DeleteMcpNamedTokenCommand.Execute(null);
        Assert.IsEmpty(vm.McpNamedTokens);
        StringAssert.Contains(vm.McpNamedTokenStatus, "已撤销");
    }
}

[TestClass]
public sealed class BackupSyncSettingsTests
{
    private string _dir = null!;
    private ConfigStore _store = null!;
    private SettingsService _settings = null!;
    private Attoy.Security.VaultStore _vault = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-s31-ui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _store = ConfigStore.Open(Path.Combine(_dir, "config.db"));
        _settings = new SettingsService(_store);
        _vault = Attoy.Security.VaultStore.OpenOrCreate(Path.Combine(_dir, "vault.json"), new Attoy.Security.MemoryKeyStore());
    }

    [TestCleanup]
    public void Cleanup()
    {
        _store.Dispose();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private SettingsPageViewModel CreateVm()
    {
        return new SettingsPageViewModel(_settings, _ => { }, _vault, store: _store) { DataDirectory = _dir };
    }

    [TestMethod]
    public void Backup_export_and_import_round_trip_from_settings_page()
    {
        new HostCatalog(_store).Add(new Host { Label = "backup-host", Address = "10.0.0.7", Port = 22, User = "u" });
        var vm = CreateVm();
        var imported = 0;
        vm.BackupImported += () => imported++;
        var path = Path.Combine(_dir, "roundtrip.attoybak");
        vm.ExportBackup(path, "backup-password");
        Assert.IsTrue(File.Exists(path));
        StringAssert.Contains(vm.BackupStatusMessage, "已导出");
        Assert.DoesNotContain("backup-host", File.ReadAllText(path));

        vm.ImportBackup(path, "backup-password");
        StringAssert.Contains(vm.BackupStatusMessage, "已导入");
        Assert.AreEqual(1, imported);
        Assert.IsTrue(File.Exists(Path.Combine(_dir, "config.db.before-restore")));

        vm.ImportBackup(path, "wrong-password");
        StringAssert.Contains(vm.BackupStatusMessage, "失败");
    }

    [TestMethod]
    public void Sync_settings_save_validation_scopes_and_vault_secrets()
    {
        var vm = CreateVm();
        Assert.HasCount(14, vm.SyncScopes);
        Assert.IsFalse(vm.SyncScopes.Any(s => s.Label.Contains("S3-", StringComparison.Ordinal)));
        StringAssert.Contains(vm.SyncScopes.Single(s => s.Scope == Attoy.Sync.SyncScope.Notes).Label, "尚未实现");
        vm.SelectedSyncBackend = vm.SyncBackendOptions.Single(o => o.Value == "webdav");
        vm.SyncWebDavUrl = "https://dav.example.test/remote/";
        vm.SyncWebDavPath = "attoy-sync.bin";
        vm.SyncWebDavUsername = "alice";
        vm.SyncWebDavPassword = "dav-secret";
        vm.SyncEncryptionPassword = "sync-secret";
        vm.SyncAuto = true;
        vm.SaveSyncSettingsCommand.Execute(null);
        StringAssert.Contains(vm.SyncStatusMessage, "已保存");
        Assert.AreEqual("webdav", _settings.GetString("sync_backend"));
        Assert.AreEqual("https://dav.example.test/remote/", _settings.GetString("sync_webdav_url"));
        Assert.IsTrue(_settings.GetBool("sync_auto"));
        Assert.AreEqual("dav-secret", _vault.GetSecret("sync:webdav-password"));
        Assert.AreEqual("sync-secret", _vault.GetSecret("sync:encryption"));
        Assert.AreEqual(string.Empty, vm.SyncWebDavPassword);
        Assert.AreEqual(string.Empty, vm.SyncEncryptionPassword);
        Assert.HasCount(14, _settings.Get<List<string>>("sync_scopes"));

        foreach (var scope in vm.SyncScopes) scope.IsEnabled = false;
        vm.SaveSyncSettingsCommand.Execute(null);
        StringAssert.Contains(vm.SyncStatusMessage, "至少启用一个同步范围");

        vm.SyncWebDavUrl = "http://dav.local/";
        vm.SyncWebDavAllowInsecure = false;
        vm.SyncScopes[0].IsEnabled = true;
        vm.SaveSyncSettingsCommand.Execute(null);
        StringAssert.Contains(vm.SyncStatusMessage, "HTTPS");
    }
}

[TestClass]
public sealed class SessionLogCoordinatorTests
{
    private string _dir = null!;
    private ConfigStore _store = null!;
    private SessionLogStore _logs = null!;
    private SettingsService _settings = null!;
    private Attoy.Core.History.CommandHistoryStore _history = null!;

    private sealed class FakeSession : TerminalSessionViewModel
    {
        public override string Title => "fake-local";
        public override string Subtitle => "fake";
        public override Task StartAsync() => Task.CompletedTask;
        public override Task SendInputAsync(byte[] data) => Task.CompletedTask;
        public override void Resize(int columns, int rows) { }
        public override void Close() { }
        public void Submit(string command) => TrackInput(System.Text.Encoding.UTF8.GetBytes(command + "\r"));
    }

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-s30-log-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _store = ConfigStore.Open(Path.Combine(_dir, "config.db"));
        _logs = new SessionLogStore(Path.Combine(_dir, "session-log.db"));
        _settings = new SettingsService(_store);
        _history = new Attoy.Core.History.CommandHistoryStore(Path.Combine(_dir, "command-history.json"));
    }

    [TestCleanup]
    public void Cleanup()
    {
        _logs.Dispose();
        _store.Dispose();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public void Attach_records_session_history_and_optional_input_then_ends()
    {
        var changed = 0;
        var coordinator = new SessionLogCoordinator(_logs, _settings, _history, () => changed++);
        var session = new FakeSession();
        coordinator.Attach(session);
        Assert.AreEqual(1, coordinator.ActiveCount);
        Assert.IsNotNull(coordinator.LogIdFor(session));
        session.Submit("ls -la");
        Assert.HasCount(1, _history.Search("ls"));
        Assert.IsEmpty(_logs.GetInputs(coordinator.LogIdFor(session)!));
        Assert.IsGreaterThanOrEqualTo(2, changed);

        _settings.Set("session_log_input", true);
        session.Submit("pwd");
        Assert.HasCount(1, _logs.GetInputs(coordinator.LogIdFor(session)!));
        Assert.AreEqual("pwd", _logs.GetInputs(coordinator.LogIdFor(session)!)[0].Text);

        coordinator.End(session);
        Assert.AreEqual(0, coordinator.ActiveCount);
        var entry = _logs.Query().Single();
        Assert.IsNotNull(entry.EndedAt);
        Assert.AreEqual("关闭会话", entry.CloseReason);
    }

    [TestMethod]
    public void EndAll_closes_every_active_session()
    {
        var coordinator = new SessionLogCoordinator(_logs, _settings, _history);
        var a = new FakeSession();
        var b = new FakeSession();
        coordinator.Attach(a);
        coordinator.Attach(b);
        coordinator.EndAll("关闭窗口");
        Assert.AreEqual(0, coordinator.ActiveCount);
        Assert.IsTrue(_logs.Query().All(e => e.EndedAt is not null && e.CloseReason == "关闭窗口"));
    }
}

public sealed class HeadlessTestApp : Application
{
    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
    }
}

public static class HeadlessTestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<HeadlessTestApp>()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .UseSkia();
}

[TestClass]
[DoNotParallelize]
public sealed class HeadlessUiSmokeTests
{
    [TestMethod]
    public void Main_window_renders_navigation_settings_and_command_palette()
    {
        var dir = Path.Combine(Path.GetTempPath(), "attoy-s30-ui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        using var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessTestAppBuilder));
        session.Dispatch(() =>
        {
            using var store = ConfigStore.Open(Path.Combine(dir, "config.db"));
            var services = new AppServices(store, new SettingsService(store), new HostCatalog(store), dir);
            using var vm = new MainWindowViewModel(services, ownsSessionState: false);
            var window = new MainWindow { DataContext = vm };
            window.Show();
            try
            {
                Assert.IsNotNull(window.Content);
                Assert.AreEqual("主机", vm.CurrentPageTitle);
                vm.SelectCommand.Execute("settings");
                Assert.IsInstanceOfType<SettingsPageViewModel>(vm.CurrentPage);
                vm.OpenCommandPalette();
                Assert.IsTrue(vm.IsCommandPaletteOpen);
                vm.CloseCommandPalette();
                var frame = window.CaptureRenderedFrame();
                Assert.IsNotNull(frame);
                Assert.IsGreaterThan(0, frame.PixelSize.Width);
                Assert.IsGreaterThan(0, frame.PixelSize.Height);
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);
        try { Directory.Delete(dir, true); } catch (IOException) { }
    }
}

[TestClass]
public sealed class ConfigStoreChangeNotificationTests
{
    [TestMethod]
    public void Changed_fires_for_local_commit_and_restore_but_not_merge()
    {
        var dir = Path.Combine(Path.GetTempPath(), "attoy-s30-change-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        using var store = ConfigStore.Open(Path.Combine(dir, "config.db"));
        var changes = 0;
        store.Changed += () => changes++;
        store.Commit(new Change
        {
            Put = { new RecordEntry { Kind = "host", Id = "h1", Payload = "{}"u8.ToArray() } },
        });
        Assert.AreEqual(1, changes);
        var remote = new Attoy.Core.Records.Record
        {
            Kind = "host",
            Id = "h2",
            Stamp = store.NextStamp(),
            Payload = "{}"u8.ToArray(),
        };
        store.Merge([remote]);
        Assert.AreEqual(1, changes);
        store.RestoreRecords([new Attoy.Core.Records.Record
        {
            Kind = "host",
            Id = "h3",
            Stamp = store.NextStamp(),
            Payload = "{}"u8.ToArray(),
        }]);
        Assert.AreEqual(2, changes);
        try { Directory.Delete(dir, true); } catch (IOException) { }
    }
}

[TestClass]
public sealed class S30PerformanceBaselineTests
{
    [TestMethod]
    public void Main_window_view_model_construction_stays_bounded()
    {
        var dir = Path.Combine(Path.GetTempPath(), "attoy-s30-perf-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        using var store = ConfigStore.Open(Path.Combine(dir, "config.db"));
        var services = new AppServices(store, new SettingsService(store), new HostCatalog(store), dir);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        using var vm = new MainWindowViewModel(services, ownsSessionState: false);
        sw.Stop();
        Assert.IsLessThan(10_000, sw.ElapsedMilliseconds, $"MainWindowViewModel construction took {sw.ElapsedMilliseconds} ms");
        Console.WriteLine($"main_window_vm_construct: {sw.ElapsedMilliseconds} ms");
        try { Directory.Delete(dir, true); } catch (IOException) { }
    }
}
