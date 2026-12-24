using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.Core.Hosts;
using Attoy.Core.Settings;
using Attoy.Infrastructure.Storage;
using Attoy.Protocols.Ssh;
using Attoy.Terminal;

namespace Attoy.Tests.App;

[TestClass]
public sealed class SshConnectionFactoryTests
{
    private static Host MakeHost() => new()
    {
        Id = HostId.Create(HostProtocol.Ssh, "example.com", 2222, "deploy"),
        Label = "web",
        Protocol = HostProtocol.Ssh,
        Address = "example.com",
        Port = 2222,
        User = "deploy",
        Environment = new Dictionary<string, string> { ["LANG"] = "zh_CN.UTF-8", ["TERM"] = "xterm-256color" },
        KeepAliveSeconds = 45,
        KeepAliveCountMax = 5,
        AutoReconnect = true,
        IdentitiesOnly = true,
        AgentForwarding = true,
        X11Forwarding = true,
    };

    [TestMethod]
    public void Maps_all_host_and_global_connection_fields()
    {
        var options = SshConnectionFactory.Create(
            MakeHost(),
            new SshConnectionCredentials("secret", "/keys/id_ed25519", "phrase", true),
            "/tmp/attoy-data",
            settings: null,
            hostKeyVerifier: (_, _) => ValueTask.FromResult(SshHostKeyDecision.Reject),
            promptHandler: (_, _) => ValueTask.FromResult<string?>(null),
            stageReporter: _ => { });

        Assert.AreEqual("example.com", options.Host);
        Assert.AreEqual(2222, options.Port);
        Assert.AreEqual("deploy", options.User);
        Assert.AreEqual("secret", options.Password);
        Assert.AreEqual("/keys/id_ed25519", options.PrivateKeyPath);
        Assert.AreEqual("phrase", options.PrivateKeyPassphrase);
        Assert.IsTrue(options.UseAgent);
        Assert.AreEqual(Path.Combine("/tmp/attoy-data", "known_hosts"), options.KnownHostsPath);
        Assert.AreEqual(TimeSpan.FromSeconds(45), options.KeepAliveInterval);
        Assert.AreEqual(5, options.KeepAliveCountMax);
        Assert.IsTrue(options.AutoReconnect);
        Assert.IsTrue(options.IdentitiesOnly);
        Assert.IsTrue(options.ForwardAgent);
        Assert.IsTrue(options.ForwardX11);
        Assert.AreEqual(TimeSpan.FromSeconds(15), options.ConnectTimeout);
        Assert.AreEqual("zh_CN.UTF-8", options.Environment!["LANG"]);
        Assert.AreEqual("xterm-256color", options.Environment!["TERM"]);
    }

    [TestMethod]
    public void Global_timeout_and_keepalive_settings_apply_when_host_leaves_them_empty()
    {
        var dir = Path.Combine(Path.GetTempPath(), "attoy-conn-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            using var store = ConfigStore.Open(Path.Combine(dir, "config.db"));
            var settings = new SettingsService(store);
            settings.Set("connection_timeout_seconds", 42);
            settings.Set("connection_keepalive_seconds", 90);
            var host = new Host { Label = "h", Address = "a.example", Port = 22, User = "u" };
            var options = SshConnectionFactory.Create(
                host,
                new SshConnectionCredentials(null, null, null, false),
                dir, settings, null, null);
            Assert.AreEqual(TimeSpan.FromSeconds(42), options.ConnectTimeout);
            Assert.AreEqual(TimeSpan.FromSeconds(90), options.KeepAliveInterval);
            Assert.AreEqual(3, options.KeepAliveCountMax);
            Assert.IsNull(options.Environment);
            Assert.IsTrue(options.AutoReconnect); // global connection_reconnect defaults to on
            Assert.IsFalse(options.ForwardAgent);
            Assert.IsFalse(options.ForwardX11);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    [TestMethod]
    public void Non_ssh_protocol_is_rejected_instead_of_silently_dialing_ssh()
    {
        var host = new Host { Label = "rdp", Protocol = HostProtocol.Rdp, Address = "win.example", Port = 3389, User = "u" };
        Assert.ThrowsExactly<NotSupportedException>(() => SshConnectionFactory.Create(
            host, new SshConnectionCredentials(null, null, null, false), "/tmp/x", null, null, null));
    }
}

[TestClass]
public sealed class TerminalPreferencesAndEncodingTests
{
    private string _dir = null!;
    private ConfigStore _store = null!;
    private SettingsService _settings = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-prefs-" + Guid.NewGuid().ToString("N"));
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
    public void Preferences_read_terminal_settings_and_fall_back_safely()
    {
        Assert.AreEqual(13, TerminalPreferences.FromSettings(_settings).FontSize);
        Assert.AreEqual(5000, TerminalPreferences.FromSettings(_settings).ScrollbackLines);

        _settings.Set("terminal_font_size", 18);
        _settings.Set("terminal_font_family", "JetBrains Mono");
        _settings.Set("terminal_scrollback", 10000);
        _settings.Set("terminal_scrollback_unlimited", true);
        _settings.Set("terminal_copy_on_select", true);
        _settings.Set("terminal_right_click_paste", true);
        _settings.Set("terminal_clipboard", "allow");
        _settings.Set("terminal_padding", 8);
        _settings.Set("terminal_line_height", 1.25);
        _settings.Set("terminal_cursor_shape", "bar");
        _settings.Set("terminal_cursor_blink", true);
        _settings.Set("terminal_intense_bold", false);
        _settings.Set("local_shell_path", "/bin/zsh");
        _settings.Set("local_shell_args", "-l -i");
        _settings.Set("local_shell_env", "FOO=bar;BAZ=\"q u x\"");
        _settings.Set("terminal_background_opacity", 0.65);
        _settings.Set("terminal_background_image", "/tmp/bg.png");
        var prefs = TerminalPreferences.FromSettings(_settings);
        Assert.AreEqual(18, prefs.FontSize);
        Assert.AreEqual("JetBrains Mono", prefs.FontFamily);
        Assert.AreEqual(TerminalPreferences.UnlimitedScrollback, prefs.ScrollbackLines);
        Assert.IsTrue(prefs.CopyOnSelect);
        Assert.IsTrue(prefs.RightClickPaste);
        Assert.AreEqual("allow", prefs.ClipboardPolicy);
        Assert.AreEqual(8, prefs.Padding);
        Assert.AreEqual(1.25, prefs.LineHeightFactor);
        Assert.AreEqual("bar", prefs.CursorShape);
        Assert.IsTrue(prefs.CursorBlink);
        Assert.IsFalse(prefs.IntenseBold);
        Assert.AreEqual("/bin/zsh", prefs.LocalShellPath);
        Assert.AreEqual("-l -i", prefs.LocalShellArgs);
        Assert.AreEqual("FOO=bar;BAZ=\"q u x\"", prefs.LocalShellEnv);
        Assert.AreEqual(0.65, prefs.BackgroundOpacity);
        Assert.AreEqual("/tmp/bg.png", prefs.BackgroundImagePath);
        var env = ShellEnvironment.Parse(prefs.LocalShellEnv);
        Assert.AreEqual("bar", env["FOO"]);
        Assert.AreEqual("q u x", env["BAZ"]);
        Assert.AreEqual("/mnt/c/Users/me", WslPathMapper.ToWslPath("C:\\Users\\me"));
        Assert.AreEqual("/home/me", WslPathMapper.ToWslPath("\\\\wsl$\\Ubuntu\\home\\me"));
        Assert.AreEqual("/mnt/d/work", WslPathMapper.ToWslPath("D:/work"));
        CollectionAssert.AreEqual(new[] { "-d", "Ubuntu", "--cd", "/mnt/c/work", "--", "/bin/sh", "-l" },
            WslPathMapper.ApplyCd(["-d", "Ubuntu", "--cd", "~", "--", "/bin/sh", "-l"], "/mnt/c/work").ToArray());
        CollectionAssert.AreEqual(new[] { "-l", "-i", "a b", "c\"d" }, ShellArguments.Split("-l -i 'a b' \"c\\\"d\"").ToArray());
    }

    [TestMethod]
    public void Shell_encoding_converts_gbk_and_falls_back_to_utf8()
    {
        var gbk = ShellEncoding.ForName("gbk");
        Assert.IsFalse(gbk.IsUtf8);
        var raw = gbk.EncodeText("你好");
        CollectionAssert.AreEqual(new byte[] { 0xC4, 0xE3, 0xBA, 0xC3 }, raw);
        var emulator = gbk.ToEmulator(raw);
        Assert.AreEqual("你好", System.Text.Encoding.UTF8.GetString(emulator));
        CollectionAssert.AreEqual(raw, gbk.FromEmulator(emulator));

        var utf8 = ShellEncoding.ForName("not-an-encoding");
        Assert.IsTrue(utf8.IsUtf8);
        Assert.AreEqual("abc", System.Text.Encoding.UTF8.GetString(utf8.ToEmulator("abc"u8.ToArray())));
    }

    [TestMethod]
    public void Settings_page_persists_terminal_preferences_and_raises_changes()
    {
        var changed = 0;
        var vm = new SettingsPageViewModel(_settings, _ => { });
        vm.TerminalPreferencesChanged += () => changed++;

        vm.SelectedFontSize = vm.FontSizeOptions.First(option => option.Value == 16);
        Assert.AreEqual(16, _settings.GetInt("terminal_font_size"));
        Assert.AreEqual(1, changed);
        vm.SelectedScrollback = vm.ScrollbackOptions.First(option => option.Value == 10000);
        Assert.AreEqual(10000, _settings.GetInt("terminal_scrollback"));
        vm.UnlimitedScrollback = true;
        Assert.IsTrue(_settings.GetBool("terminal_scrollback_unlimited"));
        vm.CopyOnSelect = true;
        Assert.IsTrue(_settings.GetBool("terminal_copy_on_select"));
        vm.RightClickPaste = true;
        Assert.IsTrue(_settings.GetBool("terminal_right_click_paste"));
        vm.SelectedClipboardPolicy = vm.ClipboardPolicyOptions.First(option => option.Value == "allow");
        Assert.AreEqual("allow", _settings.GetString("terminal_clipboard"));
        vm.TerminalFontFamily = "JetBrains Mono";
        vm.TerminalPaddingText = "6";
        vm.TerminalLineHeightText = "1.2";
        vm.SelectedCursorShape = vm.CursorShapeOptions.First(option => option.Value == "underline");
        vm.CursorBlink = true;
        vm.IntenseBold = false;
        vm.LocalShellPath = "/bin/bash";
        vm.LocalShellArgs = "-l";
        vm.LocalShellEnv = "TERM=xterm";
        vm.TerminalBackgroundOpacityText = "0.5";
        vm.TerminalBackgroundImage = "/tmp/theme.png";
        Assert.AreEqual("JetBrains Mono", _settings.GetString("terminal_font_family"));
        Assert.AreEqual(6, _settings.GetInt("terminal_padding"));
        Assert.AreEqual(1.2, _settings.Get<double>("terminal_line_height"));
        Assert.AreEqual("underline", _settings.GetString("terminal_cursor_shape"));
        Assert.IsTrue(_settings.GetBool("terminal_cursor_blink"));
        Assert.IsFalse(_settings.GetBool("terminal_intense_bold"));
        Assert.AreEqual("/bin/bash", _settings.GetString("local_shell_path"));
        Assert.AreEqual("-l", _settings.GetString("local_shell_args"));
        Assert.AreEqual("TERM=xterm", _settings.GetString("local_shell_env"));
        Assert.AreEqual(0.5, _settings.Get<double>("terminal_background_opacity"));
        Assert.AreEqual("/tmp/theme.png", _settings.GetString("terminal_background_image"));
        Assert.AreEqual(17, changed);

        // External changes reload without writing or raising change events.
        _settings.Set("terminal_font_size", 20);
        _settings.Set("terminal_clipboard", "block");
        vm.ReloadValuesCommand.Execute(null);
        Assert.AreEqual(20, vm.SelectedFontSize.Value);
        Assert.AreEqual("block", vm.SelectedClipboardPolicy.Value);
        Assert.AreEqual(17, changed);
    }
}

[TestClass]
public sealed class TerminalOsc52AndScrollbackTests
{
    private static void Feed(TerminalEmulator term, string text) => term.Feed(System.Text.Encoding.UTF8.GetBytes(text));

    [TestMethod]
    public void Osc52_c_write_raises_clipboard_event_and_read_query_is_ignored()
    {
        var term = new TerminalEmulator(20, 4);
        var writes = new List<string>();
        term.ClipboardWriteRequested += writes.Add;
        var payload = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("copied 中文"));
        Feed(term, $"\x1b]52;c;{payload}\x07");
        Assert.HasCount(1, writes);
        Assert.AreEqual("copied 中文", writes[0]);

        Feed(term, "\x1b]52;c;?\x1b\\");
        Feed(term, "\x1b]52;p;not-base64!!\x07");
        Assert.HasCount(1, writes);
    }

    [TestMethod]
    public void Scrollback_limit_can_change_at_runtime_and_trims_existing_history()
    {
        var term = new TerminalEmulator(10, 2, 100);
        for (var i = 0; i < 20; i++) Feed(term, $"line{i}\r\n");
        Assert.IsGreaterThan(5, term.ScrollbackCount);
        term.SetScrollbackLimit(3);
        Assert.AreEqual(3, term.ScrollbackCount);
        term.SetScrollbackLimit(TerminalPreferences.UnlimitedScrollback);
        for (var i = 0; i < 10; i++) Feed(term, $"more{i}\r\n");
        Assert.AreEqual(13, term.ScrollbackCount);
    }

    [TestMethod]
    public void Ssh_startup_commands_quote_folder_and_keep_login_command()
    {
        var host = new Host { StartFolder = "/srv/it's app", LoginCommand = "tmux attach" };
        var commands = SshTerminalViewModel.BuildStartupCommands(host);
        CollectionAssert.AreEqual(new[] { "cd -- '/srv/it'\\''s app'", "tmux attach" }, commands.ToArray());
        Assert.IsEmpty(SshTerminalViewModel.BuildStartupCommands(new Host()));
    }
}

[TestClass]
public sealed class HostAdvancedFieldsTests
{
    private string _dir = null!;
    private ConfigStore _store = null!;
    private HostCatalog _catalog = null!;
    private HostsPageViewModel _vm = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-host-adv-" + Guid.NewGuid().ToString("N"));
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

    [TestMethod]
    public void Advanced_fields_save_and_load_round_trip()
    {
        _vm.BeginNewCommand.Execute(null);
        _vm.Label = "advanced";
        _vm.Address = "10.0.0.5";
        _vm.User = "deploy";
        _vm.PortText = "2222";
        _vm.EnvironmentText = "LANG=zh_CN.UTF-8\n\nFOO=bar";
        _vm.Encoding = "gbk";
        _vm.KeepAliveSecondsText = "45";
        _vm.KeepAliveCountMaxText = "5";
        _vm.IdentitiesOnly = true;
        _vm.AutoReconnect = true;
        _vm.AgentForwarding = true;
        _vm.X11Forwarding = true;
        _vm.SaveCommand.Execute(null);
        Assert.IsFalse(_vm.HasError, _vm.ErrorMessage);

        var host = _catalog.List().Single();
        Assert.AreEqual("gbk", host.Encoding);
        Assert.AreEqual(45, host.KeepAliveSeconds);
        Assert.AreEqual(5, host.KeepAliveCountMax);
        Assert.IsTrue(host.IdentitiesOnly.GetValueOrDefault());
        Assert.IsTrue(host.AutoReconnect);
        Assert.IsTrue(host.AgentForwarding);
        Assert.IsTrue(host.X11Forwarding);
        Assert.AreEqual("zh_CN.UTF-8", host.Environment["LANG"]);
        Assert.AreEqual("bar", host.Environment["FOO"]);

        _vm.SelectedHost = _vm.Hosts.Single();
        Assert.AreEqual("LANG=zh_CN.UTF-8", _vm.EnvironmentText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)[0]);
        Assert.AreEqual("gbk", _vm.Encoding);
        Assert.AreEqual("45", _vm.KeepAliveSecondsText);
        Assert.IsTrue(_vm.AutoReconnect);
    }

    [TestMethod]
    public void Invalid_environment_or_keepalive_is_rejected_without_saving()
    {
        _vm.BeginNewCommand.Execute(null);
        _vm.Label = "bad";
        _vm.Address = "10.0.0.6";
        _vm.User = "u";
        _vm.EnvironmentText = "BROKEN";
        _vm.SaveCommand.Execute(null);
        Assert.IsTrue(_vm.HasError);
        StringAssert.Contains(_vm.ErrorMessage, "环境变量");
        Assert.IsEmpty(_catalog.List());

        _vm.EnvironmentText = "";
        _vm.KeepAliveSecondsText = "abc";
        _vm.SaveCommand.Execute(null);
        Assert.IsTrue(_vm.HasError);
        StringAssert.Contains(_vm.ErrorMessage, "保活间隔");
        _vm.KeepAliveSecondsText = "";
        _vm.KeepAliveCountMaxText = "999";
        _vm.SaveCommand.Execute(null);
        Assert.IsTrue(_vm.HasError);
        StringAssert.Contains(_vm.ErrorMessage, "保活次数");
        Assert.IsEmpty(_catalog.List());
    }

    [TestMethod]
    public void Connecting_non_ssh_host_reports_unsupported_protocol()
    {
        _vm.BeginNewCommand.Execute(null);
        _vm.SelectedProtocol = _vm.ProtocolOptions.First(option => option.Value == HostProtocol.Rdp);
        _vm.Label = "win";
        _vm.Address = "win.example";
        _vm.User = "admin";
        _vm.PortText = "3389";
        _vm.SaveCommand.Execute(null);
        _vm.SelectedHost = _vm.Hosts.Single();
        var requested = false;
        _vm.ConnectRequested += _ => requested = true;
        _vm.ConnectCommand.Execute(null);
        Assert.IsFalse(requested);
        Assert.IsTrue(_vm.HasError);
        StringAssert.Contains(_vm.ErrorMessage, "尚未接入");
    }
}
