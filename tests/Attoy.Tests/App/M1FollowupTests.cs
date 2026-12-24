using System.Net;
using System.Net.Sockets;
using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.Core.Hosts;
using Attoy.Core.Proxies;
using Attoy.Core.Settings;
using Attoy.Infrastructure.Storage;
using Attoy.Protocols.Ssh;
using Attoy.Security;

namespace Attoy.Tests.App;

[TestClass]
public sealed class M1FollowupTests
{
    private sealed class FakeSession : TerminalSessionViewModel
    {
        public override string Title => "fake";
        public override string Subtitle => "fake";
        public override Task StartAsync() => Task.CompletedTask;
        public override Task SendInputAsync(byte[] data) => Task.CompletedTask;
        public override void Resize(int columns, int rows) { }
        public override void Close() { }
    }

    private string _dir = null!;
    private ConfigStore _store = null!;
    private SettingsService _settings = null!;
    private AppServices _services = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-m1-follow-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _store = ConfigStore.Open(Path.Combine(_dir, "config.db"));
        _settings = new SettingsService(_store);
        _services = new AppServices(_store, _settings, new HostCatalog(_store), _dir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        _store.Dispose();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public void Login_prompt_helper_recognizes_su_sudo_and_chinese_prompts()
    {
        Assert.IsTrue(LoginPromptHelper.IsLoginPrompt("Password: "));
        Assert.IsTrue(LoginPromptHelper.IsLoginPrompt("some output\r\n[sudo] password for alice: "));
        Assert.IsTrue(LoginPromptHelper.IsLoginPrompt("请输入密码："));
        Assert.IsTrue(LoginPromptHelper.IsLoginPrompt("\x1b[31mPassword:\x1b[0m"));
        Assert.IsFalse(LoginPromptHelper.IsLoginPrompt("alice@host:~$ "));
        Assert.IsFalse(LoginPromptHelper.IsLoginPrompt(""));
        Assert.AreEqual("Password:", LoginPromptHelper.StripAnsi("\x1b[31mPassword:\x1b[0m"));
    }

    [TestMethod]
    public void Host_form_exposes_jump_route_proxy_and_vault_dropdowns()
    {
        var hosts = _services.Hosts;
        var target = hosts.Add(new Host { Label = "web", Address = "10.0.0.2", Port = 22, User = "u" });
        var jump = hosts.Add(new Host { Label = "bastion", Address = "10.0.0.1", Port = 22, User = "j" });
        _services.JumpRoutes.Add(new JumpRoute { Name = "office", HostIds = [jump.Id] });
        var profile = _services.ProxyProfiles.Add(new ProxyProfile { Name = "corp", Address = "127.0.0.1", Port = 1080 });
        var vault = VaultStore.OpenOrCreate(Path.Combine(_dir, "vault.json"), new MemoryKeyStore());
        vault.SetSecret("host-secret", HostCredentialSecret.Serialize(new HostCredentialSecret("pw", null, null)));

        var vm = new HostsPageViewModel(hosts, _services.JumpRoutes, _services.ProxyProfiles, vault);
        vm.SelectedHost = vm.FilteredHosts.First(item => item.Id == target.Id);
        Assert.IsTrue(vm.JumpOptions.Any(option => option.Value == jump.Id && option.Label.Contains("bastion")));
        Assert.IsTrue(vm.JumpOptions.Any(option => option.Label.StartsWith("路由 · office")));
        Assert.IsTrue(vm.ProxyOptions.Any(option => option.Value == profile.Id && option.Label.Contains("corp")));
        Assert.IsTrue(vm.ProxyOptions.Any(option => option.Value == "direct"));
        Assert.IsTrue(vm.CredentialOptions.Any(option => option.Value == "host-secret"));
        Assert.IsTrue(vm.LoginCredentialOptions.Any(option => option.Value == "host-secret"));

        vm.SelectedJump = vm.JumpOptions.First(option => option.Label.StartsWith("路由 · office"));
        vm.SelectedProxy = vm.ProxyOptions.First(option => option.Value == profile.Id);
        vm.SelectedCredential = vm.CredentialOptions.First(option => option.Value == "host-secret");
        vm.SelectedLoginCredential = vm.LoginCredentialOptions.First(option => option.Value == "host-secret");
        vm.SaveCommand.Execute(null);
        Assert.IsFalse(vm.HasError, vm.ErrorMessage);
        var saved = hosts.Get(target.Id)!;
        Assert.AreEqual(vm.SelectedJump.Value, saved.JumpHostId);
        Assert.AreEqual(profile.Id, saved.ProxyProfileId);
        Assert.AreEqual("host-secret", saved.CredentialId);
        Assert.AreEqual("host-secret", saved.LoginCredentialId);
    }

    [TestMethod]
    public void Auth_method_selects_expected_credential_bundle_and_global_reconnect_policy()
    {
        var host = new Host { Label = "h", Address = "a.test", Port = 22, User = "u", IdentityFile = "/key", AuthMethod = HostAuthMethod.Password };
        var saved = new HostCredentialSecret("pw", "phrase", null);
        var password = SshConnectionPlanner.BuildCredentials(host, saved);
        Assert.AreEqual("pw", password.Password);
        Assert.IsNull(password.IdentityFile);
        Assert.IsFalse(password.UseAgent);

        var agent = SshConnectionPlanner.BuildCredentials(host with { AuthMethod = HostAuthMethod.Agent }, saved);
        Assert.IsTrue(agent.UseAgent);
        Assert.IsNull(agent.Password);

        var key = SshConnectionPlanner.BuildCredentials(host with { AuthMethod = HostAuthMethod.PrivateKey }, saved);
        Assert.AreEqual("/key", key.IdentityFile);
        Assert.AreEqual("phrase", key.Passphrase);
        Assert.IsNull(key.Password);
        Assert.IsFalse(key.UseAgent);

        var krb = SshConnectionPlanner.BuildCredentials(host with { AuthMethod = HostAuthMethod.KerberosGssapi }, saved);
        Assert.IsTrue(krb.UseKerberos);

        _settings.Set("connection_reconnect", "off");
        var off = SshConnectionFactory.Create(host with { AutoReconnect = false }, new SshConnectionCredentials(null, null, null, false), _dir, _settings, null, null);
        Assert.IsFalse(off.AutoReconnect);
        _settings.Set("connection_reconnect", "on");
        var on = SshConnectionFactory.Create(host with { AutoReconnect = false }, new SshConnectionCredentials(null, null, null, false), _dir, _settings, null, null);
        Assert.IsTrue(on.AutoReconnect);
    }

    [TestMethod]
    public async Task Ssh_diagnostics_collect_stage_timings_and_export_redacted_log()
    {
        var host = new Host { Id = "host_x", Label = "prod", Address = "example.test", Port = 2222, User = "alice", AuthMethod = HostAuthMethod.Password, LoginCommand = "sudo -i" };
        var options = new SshConnectOptions { Host = "example.test", Port = 2222, User = "alice", Password = "super-secret-password" };
        var vm = new SshTerminalViewModel(host, options);
        vm.ReportStage("正在准备连接");
        Assert.IsTrue(vm.CanExportDiagnostics);
        var text = vm.BuildDiagnosticText();
        StringAssert.Contains(text, "Attoy SSH Diagnostic");
        StringAssert.Contains(text, "prod (host_x) alice@example.test:2222");
        StringAssert.Contains(text, "正在准备连接");
        Assert.IsFalse(text.Contains("super-secret-password", StringComparison.Ordinal));
        var path = Path.Combine(_dir, "diag", "out.txt");
        await vm.ExportDiagnosticsAsync(path);
        Assert.IsTrue(File.Exists(path));
        StringAssert.Contains(await File.ReadAllTextAsync(path), "prod");
    }

    [TestMethod]
    public async Task Cancel_connect_completes_promptly_against_silent_tcp_server()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var accepted = listener.AcceptTcpClientAsync();
        var host = new Host { Label = "slow", Address = "127.0.0.1", Port = port, User = "u" };
        var options = new SshConnectOptions
        {
            Host = "127.0.0.1", Port = port, User = "u", Password = "x",
            ConnectTimeout = TimeSpan.FromSeconds(20),
            HostKeyVerifier = (_, _) => ValueTask.FromResult(SshHostKeyDecision.Reject),
        };
        var vm = new SshTerminalViewModel(host, options);
        var start = vm.StartAsync();
        await Task.Delay(150);
        using var client = await accepted.WaitAsync(TimeSpan.FromSeconds(2));
        vm.CancelConnect();
        var completed = await Task.WhenAny(start, Task.Delay(TimeSpan.FromSeconds(4)));
        Assert.AreSame(start, completed, "cancel did not unblock connect");
        await start;
        Assert.IsFalse(vm.IsConnected);
        StringAssert.Contains(vm.StatusText, "取消");
        client.Dispose();
        listener.Stop();
    }

    [TestMethod]
    public void Terminal_zoom_updates_persisted_setting_and_all_sessions()
    {
        using var vm = new MainWindowViewModel(_services);
        var session = new FakeSession();
        vm.Workspace.AddTab(session);
        session.ReportFontSizeChanged(20);
        Assert.AreEqual(20, _settings.GetInt("terminal_font_size"));
        Assert.AreEqual(20, vm.Workspace.Preferences.FontSize);
        Assert.AreEqual(20, session.Preferences.FontSize);
    }

    [TestMethod]
    public void Clipboard_policy_decision_covers_block_ask_allow_and_fallback()
    {
        Assert.AreEqual(TerminalClipboardAction.Block, TerminalClipboardPolicy.Decide("block"));
        Assert.AreEqual(TerminalClipboardAction.Allow, TerminalClipboardPolicy.Decide("allow"));
        Assert.AreEqual(TerminalClipboardAction.Ask, TerminalClipboardPolicy.Decide("ask"));
        Assert.AreEqual(TerminalClipboardAction.Ask, TerminalClipboardPolicy.Decide("unknown"));
        Assert.AreEqual(TerminalClipboardAction.Ask, TerminalClipboardPolicy.Decide(null));
    }
}
