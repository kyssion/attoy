using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.Core.Hosts;
using Attoy.Core.Records;
using Attoy.Core.Settings;
using Attoy.Infrastructure.Storage;
using Attoy.Security;

namespace Attoy.Tests.App;

[TestClass]
public sealed class LocalOnlyModeTests
{
    private string _dir = null!;
    private ConfigStore _store = null!;
    private AppServices _services = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-localonly-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _store = ConfigStore.Open(Path.Combine(_dir, "config.db"));
        _services = new AppServices(_store, new SettingsService(_store), new HostCatalog(_store), _dir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        _services.Dispose();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public void Local_only_mode_hides_non_local_nav_and_keeps_terminal_settings()
    {
        _services.Settings.Set("local_only_mode", true);
        using var main = new MainWindowViewModel(_services);
        var visible = main.FilteredNavItems.Select(i => i.Id).ToList();
        Assert.HasCount(2, visible);
        Assert.Contains("terminal", visible);
        Assert.Contains("settings", visible);
        Assert.DoesNotContain("hosts", visible);
        Assert.DoesNotContain("snippets", visible);
        Assert.DoesNotContain("session-logs", visible);
        main.OpenCommandPalette();
        Assert.IsFalse(main.FilteredPaletteItems.Any(i => i.Title == "前往：主机"));
        Assert.IsTrue(main.FilteredPaletteItems.Any(i => i.Title == "前往：终端"));
        main.CloseCommandPalette();
    }

    [TestMethod]
    public void Local_only_mode_toggle_from_settings_restores_pages_and_keeps_tabs()
    {
        using var main = new MainWindowViewModel(_services);
        var settings = new SettingsService(_store);
        var vm = new SettingsPageViewModel(settings, _ => { });
        var before = main.FilteredNavItems.Count();
        Assert.IsGreaterThan(2, before);
        var tab = main.Workspace.AddLocalTabWithOptions(new AppLaunchOptions(), select: true);
        settings.Set("local_only_mode", true);
        main.ApplyLaunchOptions(new AppLaunchOptions());
        // Recreate main to simulate fresh settings load; tabs unaffected in the running instance.
        using var main2 = new MainWindowViewModel(_services);
        Assert.HasCount(2, main2.FilteredNavItems);
        settings.Set("local_only_mode", false);
        using var main3 = new MainWindowViewModel(_services);
        Assert.IsGreaterThan(2, main3.FilteredNavItems.Count());
        Assert.IsNotNull(tab);
    }
}

[TestClass]
public sealed class VaultEntryManagementTests
{
    private string _dir = null!;
    private VaultStore _vault = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-vaultui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _vault = VaultStore.OpenOrCreate(Path.Combine(_dir, "vault.json"), new MemoryKeyStore());
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public void Settings_page_lists_filters_and_deletes_vault_entries()
    {
        _vault.SetSecret("host:abc", "{\"password\":\"p\"}");
        _vault.SetSecret("proxy:xyz", "{}");
        _vault.SetSecret("identity:1", "{}");
        using var store = ConfigStore.Open(Path.Combine(_dir, "config.db"));
        var vm = new SettingsPageViewModel(new SettingsService(store), _ => { }, _vault);
        Assert.HasCount(3, vm.VaultEntries);
        vm.VaultEntrySearch = "proxy";
        Assert.HasCount(1, vm.VaultEntries);
        Assert.AreEqual("proxy:xyz", vm.VaultEntries[0]);
        vm.SelectedVaultEntry = vm.VaultEntries[0];
        vm.DeleteVaultEntryCommand.Execute(null);
        Assert.IsFalse(_vault.HasSecret("proxy:xyz"));
        Assert.IsTrue(_vault.HasSecret("host:abc"));
        StringAssert.Contains(vm.VaultEntryStatus, "已删除");
        vm.VaultEntrySearch = "";
        Assert.HasCount(2, vm.VaultEntries);
    }
}

[TestClass]
public sealed class DualPaneTabsTests
{
    private string _dir = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-dualpane-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public void Workspace_vertical_tab_strip_flag_tracks_settings()
    {
        var workspace = new TerminalWorkspaceViewModel();
        Assert.IsTrue(workspace.IsHorizontalTabStrip);
        workspace.ApplyTabSettings(12, false, "rename", "vertical");
        Assert.IsTrue(workspace.IsVerticalTabStrip);
        Assert.IsFalse(workspace.IsHorizontalTabStrip);
        workspace.ApplyTabSettings(12, false, "rename", "horizontal");
        Assert.IsTrue(workspace.IsHorizontalTabStrip);
    }

    [TestMethod]
    public void Settings_search_finds_specific_items_and_jumps_to_category_and_subpage()
    {
        using var store = ConfigStore.Open(Path.Combine(_dir, "search.db"));
        var vm = new SettingsPageViewModel(new SettingsService(store), _ => { });
        vm.SearchQuery = "toast";
        Assert.IsTrue(vm.FilteredSettingItems.Any(i => i.Title == "应用内提示位置"));
        StringAssert.Contains(vm.SearchStatus, "设置项");
        vm.SelectSettingItemCommand.Execute(vm.FilteredSettingItems.First(i => i.Title == "应用内提示位置"));
        Assert.AreEqual("appearance", vm.SelectedCategory?.Id);

        vm.SearchQuery = "字体";
        var font = vm.FilteredSettingItems.First(i => i.Title.Contains("终端字号"));
        vm.SelectSettingItemCommand.Execute(font);
        Assert.AreEqual("terminal", vm.SelectedCategory?.Id);
        Assert.IsTrue(vm.IsTerminalDisplay);
        vm.SearchQuery = "definitely-no-such-setting";
        Assert.IsEmpty(vm.FilteredSettingItems);
        Assert.IsEmpty(vm.FilteredCategories);
    }

    [TestMethod]
    public void Dual_pane_view_model_adds_duplicates_closes_tabs_sharing_queue()
    {
        var first = new FilePanelViewModel(_dir);
        var vm = new FileDualPaneViewModel(first);
        Assert.HasCount(1, vm.Tabs);
        Assert.AreSame(first, vm.SelectedTab);
        Assert.IsFalse(vm.CanCloseTab);

        vm.NewLocalTabCommand.Execute(null);
        Assert.HasCount(2, vm.Tabs);
        Assert.IsTrue(vm.CanCloseTab);
        Assert.AreSame(vm.TransferQueue, vm.Tabs[1].TransferQueue);
        Assert.AreEqual(_dir, vm.Tabs[1].LocalBrowser.CurrentPath);

        vm.DuplicateTabCommand.Execute(null);
        Assert.HasCount(3, vm.Tabs);
        Assert.AreSame(vm.TransferQueue, vm.Tabs[2].TransferQueue);

        vm.CloseTabCommand.Execute(null);
        Assert.HasCount(2, vm.Tabs);
        vm.CloseTabCommand.Execute(null);
        Assert.HasCount(1, vm.Tabs);
        Assert.IsFalse(vm.CanCloseTab);
        vm.CloseTabCommand.Execute(null);
        Assert.HasCount(1, vm.Tabs);
    }
}

[TestClass]
public sealed class ShortcutCustomizationTests
{
    private string _dir = null!;
    private ConfigStore _store = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-shortcuts-" + Guid.NewGuid().ToString("N"));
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
    public void Shortcut_store_persists_overrides_and_clear()
    {
        var store = new CommandShortcutStore(_store);
        Assert.IsEmpty(store.Load());
        store.SetOverride("terminal.new_local", "Alt+F9");
        store.SetOverride("terminal.close_tab", "Alt+F10");
        var loaded = store.Load();
        Assert.HasCount(2, loaded);
        Assert.AreEqual("Alt+F9", loaded["terminal.new_local"]);
        store.SetOverride("terminal.new_local", null);
        Assert.HasCount(1, store.Load());
        store.Clear();
        Assert.IsEmpty(store.Load());
    }

    [TestMethod]
    public void Settings_page_edits_detects_conflicts_and_resets_shortcuts()
    {
        var registry = new CommandRegistry();
        var executed = 0;
        registry.Register(new AppCommand("a.one", "命令一", "", "测试", "CtrlOrCmd+Shift+P", () => executed++));
        registry.Register(new AppCommand("a.two", "命令二", "", "测试", "CtrlOrCmd+Shift+T", () => executed++));
        var store = new CommandShortcutStore(_store);
        var vm = new SettingsPageViewModel(new SettingsService(_store), _ => { });
        vm.ConfigureShortcuts(registry, store);
        Assert.HasCount(2, vm.EditableShortcuts);
        vm.SelectedShortcut = vm.EditableShortcuts.First(s => s.CommandId == "a.one");
        vm.ShortcutGestureInput = "Alt+F9";
        vm.SaveShortcutCommand.Execute(null);
        Assert.AreEqual("Alt+F9", registry.EffectiveGesture("a.one"));
        Assert.AreEqual("Alt+F9", store.Load()["a.one"]);
        Assert.IsTrue(CommandRegistry.Matches(registry.EffectiveGesture("a.one")!, Avalonia.Input.Key.F9, Avalonia.Input.KeyModifiers.Alt));
        StringAssert.Contains(vm.ShortcutStatusMessage, "已保存");

        vm.SelectedShortcut = vm.EditableShortcuts.First(s => s.CommandId == "a.two");
        vm.ShortcutGestureInput = "Alt+F9";
        vm.SaveShortcutCommand.Execute(null);
        Assert.AreEqual("CtrlOrCmd+Shift+T", registry.EffectiveGesture("a.two"));
        StringAssert.Contains(vm.ShortcutStatusMessage, "冲突");

        vm.SelectedShortcut = vm.EditableShortcuts.First(s => s.CommandId == "a.one");
        vm.ShortcutGestureInput = "not+a+gesture";
        vm.SaveShortcutCommand.Execute(null);
        StringAssert.Contains(vm.ShortcutStatusMessage, "格式无效");
        vm.ResetShortcutCommand.Execute(null);
        Assert.AreEqual("CtrlOrCmd+Shift+P", registry.EffectiveGesture("a.one"));
        Assert.IsFalse(store.Load().ContainsKey("a.one"));
    }
}

[TestClass]
public sealed class SidebarPreferencesTests
{
    private string _dir = null!;
    private ConfigStore _store = null!;
    private AppServices _services = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-sidebar-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _store = ConfigStore.Open(Path.Combine(_dir, "config.db"));
        _services = new AppServices(_store, new SettingsService(_store), new HostCatalog(_store), _dir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        _services.Dispose();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public void Hidden_pages_and_order_apply_to_main_window_nav()
    {
        _services.Settings.Set("nav_hidden_pages", new List<string> { "snippets", "hosts" });
        _services.Settings.Set("nav_order", new List<string> { "settings", "terminal" });
        using var main = new MainWindowViewModel(_services);
        var ids = main.FilteredNavItems.Select(i => i.Id).ToList();
        Assert.AreEqual("settings", ids[0]);
        Assert.AreEqual("terminal", ids[1]);
        Assert.DoesNotContain("snippets", ids);
        Assert.Contains("hosts", ids); // hosts cannot be hidden
    }

    [TestMethod]
    public void Settings_page_toggles_and_reorders_sidebar_pages()
    {
        var vm = new SettingsPageViewModel(new SettingsService(_store), _ => { });
        var applied = 0;
        var nav = new List<NavItem>
        {
            new() { Id = "hosts", Title = "主机", Glyph = "H" },
            new() { Id = "terminal", Title = "终端", Glyph = "T" },
            new() { Id = "snippets", Title = "快捷命令", Glyph = "S" },
            new() { Id = "settings", Title = "设置", Glyph = "G" },
        };
        vm.ConfigureSidebar(nav, () => applied++);
        Assert.HasCount(4, vm.SidebarPages);
        var snippets = vm.SidebarPages.First(p => p.Id == "snippets");
        Assert.IsTrue(snippets.CanHide);
        snippets.IsVisible = false;
        Assert.AreEqual(1, applied);
        Assert.Contains("snippets", _services.Settings.Get<List<string>>("nav_hidden_pages"));
        var hosts = vm.SidebarPages.First(p => p.Id == "hosts");
        Assert.IsFalse(hosts.CanHide);
        hosts.IsVisible = false;
        Assert.IsTrue(hosts.IsVisible);

        vm.MoveSidebarUpCommand.Execute(snippets);
        var order = _services.Settings.Get<List<string>>("nav_order");
        Assert.AreEqual("snippets", order[1]);
        Assert.AreEqual(2, applied);
    }
}
