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
