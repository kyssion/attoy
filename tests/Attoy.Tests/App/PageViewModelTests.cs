using Attoy.App.ViewModels;
using Attoy.Core.Hosts;
using Attoy.Core.Settings;
using Attoy.Infrastructure.Storage;

namespace Attoy.Tests.App;

[TestClass]
public sealed class HostsPageViewModelTests
{
    private string _dir = null!;
    private ConfigStore _store = null!;
    private HostCatalog _catalog = null!;
    private HostsPageViewModel _vm = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-hosts-vm-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _store = ConfigStore.Open(Path.Combine(_dir, "config.db"));
        _catalog = new HostCatalog(_store);
        _vm = new HostsPageViewModel(_catalog);
    }

    [TestCleanup]
    public void Cleanup()
    {
        _store.Dispose();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private void FillNew(string label, string address, string user = "deploy", string port = "22")
    {
        _vm.BeginNewCommand.Execute(null);
        _vm.Label = label;
        _vm.Address = address;
        _vm.User = user;
        _vm.PortText = port;
    }

    [TestMethod]
    public void New_host_saves_normalizes_lists_and_closes_editor()
    {
        FillNew("prod-web", "10.0.0.8", "deploy", "2222");
        _vm.SelectedProtocol = _vm.ProtocolOptions[0]; // SSH (already selected; no port reset)
        _vm.PortText = "2222";
        _vm.Group = "/prod/web/";
        _vm.TagsText = "prod, web";
        _vm.Notes = "primary";
        _vm.SaveCommand.Execute(null);
        Assert.IsFalse(_vm.HasError, _vm.ErrorMessage);
        Assert.IsFalse(_vm.IsEditorOpen);
        Assert.HasCount(1, _vm.Hosts);
        Assert.AreEqual("prod-web", _vm.Hosts[0].Label);
        Assert.AreEqual("10.0.0.8:2222", _vm.Hosts[0].AddressLine);
        Assert.HasCount(1, _catalog.List());
        Assert.AreEqual("prod/web", _catalog.List()[0].Group);
        CollectionAssert.AreEqual(new[] { "prod", "web" }, _catalog.List()[0].Tags.ToArray());
    }

    [TestMethod]
    public void Choosing_protocol_in_new_mode_fills_its_default_port()
    {
        _vm.BeginNewCommand.Execute(null);
        Assert.AreEqual("22", _vm.PortText);
        _vm.SelectedProtocol = _vm.ProtocolOptions.First(p => p.Value == HostProtocol.Rdp);
        Assert.AreEqual("3389", _vm.PortText);
        _vm.SelectedProtocol = _vm.ProtocolOptions.First(p => p.Value == HostProtocol.Vnc);
        Assert.AreEqual("5900", _vm.PortText);
    }

    [TestMethod]
    public void Validation_errors_keep_editor_open_and_do_not_persist()
    {
        _vm.BeginNewCommand.Execute(null);
        _vm.PortText = "abc";
        _vm.SaveCommand.Execute(null);
        Assert.IsTrue(_vm.HasError);
        StringAssert.Contains(_vm.ErrorMessage, "端口");
        Assert.IsTrue(_vm.IsEditorOpen);

        _vm.PortText = "22";
        _vm.SaveCommand.Execute(null);
        Assert.IsTrue(_vm.HasError);
        StringAssert.Contains(_vm.ErrorMessage, "名称");
        StringAssert.Contains(_vm.ErrorMessage, "地址");
        Assert.IsEmpty(_catalog.List());
    }

    [TestMethod]
    public void Duplicate_target_is_rejected_with_message()
    {
        FillNew("first", "10.0.0.1");
        _vm.SaveCommand.Execute(null);
        Assert.IsFalse(_vm.HasError);

        FillNew("second", "10.0.0.1");
        _vm.SaveCommand.Execute(null);
        Assert.IsTrue(_vm.HasError);
        StringAssert.Contains(_vm.ErrorMessage, "已经存在");
        Assert.HasCount(1, _catalog.List());
    }

    [TestMethod]
    public void Selecting_host_loads_editor_and_save_updates()
    {
        FillNew("before", "10.0.0.2");
        _vm.SaveCommand.Execute(null);
        var item = _vm.Hosts[0];
        _vm.SelectedHost = item;
        Assert.IsTrue(_vm.IsEditorOpen);
        Assert.IsFalse(_vm.IsNewHost);
        Assert.AreEqual("before", _vm.Label);
        Assert.AreEqual("10.0.0.2", _vm.Address);

        _vm.Label = "after";
        _vm.Notes = "updated";
        _vm.SaveCommand.Execute(null);
        Assert.IsFalse(_vm.HasError, _vm.ErrorMessage);
        Assert.AreEqual("after", _catalog.List()[0].Label);
        Assert.AreEqual("updated", _catalog.List()[0].Notes);
        Assert.AreEqual("after", _vm.Hosts[0].Label);
    }

    [TestMethod]
    public void Stale_edit_reports_conflict_and_keeps_concurrent_change()
    {
        FillNew("original", "10.0.0.3");
        _vm.SaveCommand.Execute(null);
        _vm.SelectedHost = _vm.Hosts[0];
        _vm.Label = "mine";

        var current = _catalog.Get( _catalog.List()[0].Id)!;
        var revision = _catalog.GetRevision(current.Id)!;
        _catalog.Update(current with { Label = "other-window" }, revision);

        _vm.SaveCommand.Execute(null);
        Assert.IsTrue(_vm.HasError);
        StringAssert.Contains(_vm.ErrorMessage, "其他窗口");
        Assert.AreEqual("other-window", _catalog.List()[0].Label);
    }

    [TestMethod]
    public void Connect_command_raises_event_with_selected_host()
    {
        FillNew("connect-me", "10.0.0.9");
        _vm.SaveCommand.Execute(null);
        Host? requested = null;
        _vm.ConnectRequested += host => requested = host;
        _vm.ConnectCommand.Execute(null); // nothing selected yet
        Assert.IsNull(requested);
        _vm.SelectedHost = _vm.Hosts[0];
        _vm.ConnectCommand.Execute(null);
        Assert.IsNotNull(requested);
        Assert.AreEqual("connect-me", requested.Label);
    }

    [TestMethod]
    public void Search_filters_and_delete_requires_confirmation()
    {
        FillNew("alpha", "10.0.0.4", "ops");
        _vm.TagsText = "prod";
        _vm.SaveCommand.Execute(null);
        FillNew("beta", "10.0.0.5", "dev");
        _vm.SaveCommand.Execute(null);
        Assert.HasCount(2, _vm.Hosts);

        _vm.SearchQuery = "prod";
        Assert.HasCount(1, _vm.FilteredHosts);
        Assert.AreEqual("alpha", _vm.FilteredHosts[0].Label);

        _vm.SearchQuery = "beta";
        Assert.HasCount(1, _vm.FilteredHosts);
        _vm.SelectedHost = _vm.FilteredHosts[0];
        _vm.RequestDeleteCommand.Execute(null);
        Assert.IsTrue(_vm.IsDeleteConfirming);
        Assert.HasCount(2, _catalog.List());
        _vm.CancelDeleteCommand.Execute(null);
        Assert.IsFalse(_vm.IsDeleteConfirming);

        _vm.RequestDeleteCommand.Execute(null);
        _vm.ConfirmDeleteCommand.Execute(null);
        Assert.IsFalse(_vm.IsDeleteConfirming);
        Assert.IsFalse(_vm.IsEditorOpen);
        Assert.HasCount(1, _catalog.List());
        Assert.AreEqual("alpha", _catalog.List()[0].Label);
    }
}

[TestClass]
public sealed class SettingsPageViewModelTests
{
    private string _dir = null!;
    private ConfigStore _store = null!;
    private SettingsService _settings = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-settings-vm-" + Guid.NewGuid().ToString("N"));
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

    [TestMethod]
    public void Theme_selection_persists_and_applies()
    {
        string? applied = null;
        var vm = new SettingsPageViewModel(_settings, value => applied = value);
        Assert.AreEqual("system", vm.SelectedTheme.Value);
        Assert.AreEqual("zh-CN", vm.LanguageValue);
        Assert.AreEqual("13", vm.TerminalFontSize);
        Assert.AreEqual("5000", vm.Scrollback);

        vm.SelectedTheme = vm.ThemeOptions.First(t => t.Value == "dark");
        Assert.AreEqual("dark", _settings.GetString("theme"));
        Assert.AreEqual("dark", applied);
        StringAssert.Contains(vm.StatusMessage, "已保存");

        // Another surface changes the setting; SyncTheme refreshes without writing.
        _settings.Set("theme", "light");
        applied = null;
        vm.SyncTheme();
        Assert.AreEqual("light", vm.SelectedTheme.Value);
        Assert.IsNull(applied);
    }

    [TestMethod]
    public void ReloadValues_reflects_settings_changed_elsewhere()
    {
        var vm = new SettingsPageViewModel(_settings, _ => { });
        _settings.Set("terminal_font_size", 16);
        _settings.Set("terminal_scrollback_unlimited", true);
        _settings.Set("language", "en");
        vm.ReloadValuesCommand.Execute(null);
        Assert.AreEqual("16", vm.TerminalFontSize);
        Assert.AreEqual("无限", vm.Scrollback);
        Assert.AreEqual("en", vm.LanguageValue);
    }

    [TestMethod]
    public void Terminal_scheme_selection_persists_and_raises_event()
    {
        var changed = 0;
        var vm = new SettingsPageViewModel(_settings, _ => { });
        vm.TerminalSchemeChanged += () => changed++;
        Assert.AreEqual(string.Empty, vm.Theme.SelectedDarkScheme.Value);
        Assert.AreEqual(string.Empty, vm.Theme.SelectedLightScheme.Value);
        Assert.IsGreaterThanOrEqualTo(12, vm.Theme.TerminalSchemeOptions.Count);

        var dracula = vm.Theme.TerminalSchemeOptions.First(option => option.Value == "dracula");
        vm.Theme.SelectedDarkScheme = dracula;
        Assert.AreEqual("dracula", _settings.GetString("terminal_scheme_dark"));
        Assert.AreEqual(string.Empty, _settings.GetString("terminal_scheme_light"));
        Assert.AreEqual(1, changed);
        StringAssert.Contains(vm.StatusMessage, "Dracula");

        var github = vm.Theme.TerminalSchemeOptions.First(option => option.Value == "github-light");
        vm.Theme.SelectedLightScheme = github;
        Assert.AreEqual("github-light", _settings.GetString("terminal_scheme_light"));
        Assert.AreEqual(2, changed);

        // Reload picks up external changes and maps unknown ids to the default option.
        _settings.Set("terminal_scheme_dark", "unknown-scheme");
        _settings.Set("terminal_scheme_light", "solarized-light");
        vm.ReloadValuesCommand.Execute(null);
        Assert.AreEqual(string.Empty, vm.Theme.SelectedDarkScheme.Value);
        Assert.AreEqual("solarized-light", vm.Theme.SelectedLightScheme.Value);
        Assert.AreEqual(2, changed);
    }

    [TestMethod]
    public void Vault_commands_raise_events_and_refresh_state()
    {
        var vault = Attoy.Security.VaultStore.OpenOrCreate(
            Path.Combine(_dir, "vault.json"), new Attoy.Security.MemoryKeyStore());
        var vm = new SettingsPageViewModel(_settings, _ => { }, vault);
        Assert.IsTrue(vm.IsVaultUnlocked);
        Assert.IsTrue(vm.CanLockVault);
        Assert.IsTrue(vm.CanSetMasterPassword);
        Assert.IsFalse(vm.CanUnlockVault);
        Assert.IsFalse(vm.CanChangeMasterPassword);
        Assert.IsFalse(vm.CanRemoveMasterPassword);
        StringAssert.Contains(vm.VaultStatus, "未设置主密码");

        var setRequested = 0;
        vm.VaultSetPasswordRequested += () => setRequested++;
        vm.SetMasterPasswordCommand.Execute(null);
        Assert.AreEqual(1, setRequested);

        vault.SetMasterPassword("master-pass-123", Attoy.Security.VaultKdfOptions.TestFast);
        vm.RefreshVaultState();
        Assert.IsTrue(vm.CanChangeMasterPassword);
        Assert.IsTrue(vm.CanRemoveMasterPassword);
        Assert.IsFalse(vm.CanSetMasterPassword);
        StringAssert.Contains(vm.VaultStatus, "已设置主密码");

        var changeRequested = 0;
        vm.VaultChangePasswordRequested += () => changeRequested++;
        vm.ChangeMasterPasswordCommand.Execute(null);
        Assert.AreEqual(1, changeRequested);

        vm.LockVaultCommand.Execute(null);
        Assert.IsFalse(vault.IsUnlocked);
        Assert.IsFalse(vm.CanLockVault);
        Assert.IsTrue(vm.CanUnlockVault);
        Assert.IsFalse(vm.CanSetMasterPassword);
        StringAssert.Contains(vm.VaultStatus, "需要主密码");
        var unlockRequested = 0;
        vm.VaultUnlockRequested += () => unlockRequested++;
        vm.UnlockVaultCommand.Execute(null);
        Assert.AreEqual(1, unlockRequested);

        vault.UnlockWithMasterPassword("master-pass-123");
        vm.RefreshVaultState();
        var removeRequested = 0;
        vm.VaultRemovePasswordRequested += () => removeRequested++;
        vm.RequestRemoveMasterPasswordCommand.Execute(null);
        Assert.IsTrue(vm.IsRemovePasswordConfirming);
        vm.CancelRemoveMasterPasswordCommand.Execute(null);
        Assert.IsFalse(vm.IsRemovePasswordConfirming);
        Assert.AreEqual(0, removeRequested);
        vm.RequestRemoveMasterPasswordCommand.Execute(null);
        vm.ConfirmRemoveMasterPasswordCommand.Execute(null);
        Assert.IsFalse(vm.IsRemovePasswordConfirming);
        Assert.AreEqual(1, removeRequested);
    }
}
