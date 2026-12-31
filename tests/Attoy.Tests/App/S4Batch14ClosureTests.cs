using System.Text;
using System.Text.Json;
using Attoy.Core.Records;
using Attoy.Ai;
using Attoy.App.Controls;
using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.Core.Highlights;
using Attoy.Core.History;
using Attoy.Core.Hosts;
using Attoy.Core.Settings;
using Attoy.Core.Triggers;
using Attoy.Import;
using Attoy.Infrastructure.Storage;
using Attoy.Security;
using Attoy.Terminal;

namespace Attoy.Tests.App;

[TestClass]
public sealed class S4Batch14ClosureTests
{
    private string _dir = null!;
    private ConfigStore _store = null!;
    private SettingsService _settings = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-s4-b14-" + Guid.NewGuid().ToString("N"));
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
        public ProbeSession(TerminalPreferences? preferences = null) : base(preferences ?? TerminalPreferences.Default) { }
        public override string Title => "Probe";
        public override string Subtitle => "fake";
        protected override bool SupportsPredictiveEcho => true;
        public List<byte[]> Sent { get; } = [];
        public override Task StartAsync() => Task.CompletedTask;
        public override Task SendInputAsync(byte[] data) { Sent.Add(data); TrackInput(data); return Task.CompletedTask; }
        public override void Resize(int columns, int rows) { }
        public override void Close() { StopRecording(); StopOutputLogging(); }
        public void Feed(string text) => FeedAndRedraw(Encoding.UTF8.GetBytes(text));
        public void Type(string text) => TrackInput(Encoding.UTF8.GetBytes(text));
    }

    private sealed class RecordingNotifier : ISystemNotifier
    {
        public List<(string Title, string Body)> Messages { get; } = [];
        public void Notify(string title, string body) => Messages.Add((title, body));
    }

    [TestMethod]
    public async Task Settings_registry_audit_controls_management_diagnostics_and_log_cleanup_work()
    {
        Assert.HasCount(131, _settings.Registry.All);
        Assert.AreEqual(33, _settings.Registry.All.Count(d => d.Scope == SettingScope.Shared));
        Assert.AreEqual(98, _settings.Registry.All.Count(d => d.Scope == SettingScope.Device));
        Assert.IsFalse(_settings.Registry.TryGet("theme_animations", out _));
        Assert.IsFalse(_settings.Registry.TryGet("theme_background_blur", out _));
        Assert.IsTrue(_settings.Registry.TryGet("terminal_sixel_advertise", out var sixelDefinition));
        Assert.AreEqual(SettingScope.Shared, sixelDefinition.Scope);
        Assert.IsTrue(_settings.Registry.TryGet("terminal_force_cursor_style", out var cursorDefinition));
        Assert.AreEqual(SettingScope.Shared, cursorDefinition.Scope);

        var hosts = new HostCatalog(_store);
        var host = hosts.Add(new Host
        {
            Label = "prod-server", Address = "10.0.0.1", Port = 22, User = "alice", Protocol = HostProtocol.Ssh,
            AutoLinksOverride = true, SixelEnabledOverride = false,
        });

        var vm = new SettingsPageViewModel(_settings, _ => { }, store: _store, hosts: hosts) { DataDirectory = _dir };
        var changed = new List<string>();
        vm.SettingChanged += changed.Add;
        Assert.IsTrue(vm.General.StartupHostOptions.Any(o => o.Id == host.Id));
        vm.General.StartupHostOptions.First(o => o.Id == host.Id).IsSelected = true;
        CollectionAssert.Contains(_settings.Get<List<string>>("startup_hosts")!, host.Id);

        vm.General.SelectedCloseOnEnd = vm.CloseOnEndOptions.First(o => o.Value == "always");
        Assert.AreEqual("always", _settings.GetString("close_on_end"));
        vm.General.ShowTerminalRtt = true;
        Assert.IsTrue(_settings.GetBool("show_terminal_rtt"));
        vm.General.WindowTitleFollowSession = false;
        Assert.IsFalse(_settings.GetBool("window_title_follow_session"));
        vm.General.TerminalSixelAdvertise = false;
        vm.General.ForceCursorStyle = true;
        vm.General.TerminalWordDelimiters = "ab";
        var prefs = TerminalPreferences.FromSettings(_settings);
        Assert.IsFalse(prefs.SixelAdvertise);
        Assert.IsTrue(prefs.ForceCursorStyle);
        Assert.AreEqual("ab", prefs.WordDelimiters);
        CollectionAssert.IsSubsetOf(new[] { "startup_hosts", "close_on_end", "show_terminal_rtt", "window_title_follow_session", "terminal_sixel_advertise", "terminal_force_cursor_style", "terminal_word_delimiters" }, changed);

        // Locate + reset a single setting from search.
        var wordDelimiter = vm.SettingEntries.First(item => item.Key == "terminal_word_delimiters");
        vm.SelectSettingItemCommand.Execute(wordDelimiter);
        Assert.AreEqual("terminal_word_delimiters", vm.LocatedSettingKey);
        Assert.IsTrue(vm.ResetLocatedSettingCommand.CanExecute(null));
        vm.ResetLocatedSettingCommand.Execute(null);
        Assert.AreEqual(" ()[]{},;|", _settings.GetString("terminal_word_delimiters"));
        Assert.AreEqual(string.Empty, vm.LocatedSettingKey);

        // Management hub surfaces navigation and per-setting reset.
        Assert.IsTrue(vm.Manage.NavigateManagementTarget("terminal:shell"));
        Assert.AreEqual("terminal", vm.SelectedCategory!.Id);
        Assert.AreEqual("shell", vm.TerminalSubpage.Value);
        Assert.IsTrue(vm.Manage.NavigateManagementTarget("files"));
        Assert.AreEqual("files", vm.SelectedCategory!.Id);
        _settings.Set("terminal_font_size", 17);
        Assert.IsTrue(vm.Manage.NavigateManagementTarget("management"));
        Assert.HasCount(1, vm.Manage.ManagementShortcuts.Where(item => item.Target == "files"));
        vm.Manage.RefreshManagementCommand.Execute(null);
        var overridden = vm.Manage.OverriddenSettings.First(item => item.Key == "terminal_font_size");
        StringAssert.Contains(vm.Manage.OverriddenSettingsSummary, "项设置已覆盖");
        vm.Manage.ResetOverriddenSettingCommand.Execute(overridden);
        Assert.AreEqual(13, _settings.GetInt("terminal_font_size"));

        // Diagnostics audit preview and application log cleanup.
        Assert.IsNotEmpty(vm.About.DiagnosticsAuditItems);
        var previewRequested = 0;
        vm.About.DiagnosticsPreviewRequested += () => previewRequested++;
        vm.About.PreviewDiagnosticsCommand.Execute(null);
        Assert.AreEqual(1, previewRequested);
        vm.About.SetDiagnosticsPreview("Attoy Diagnostics Report\npassword=***");
        Assert.IsTrue(vm.About.HasDiagnosticsPreview);
        Assert.IsTrue(vm.About.DiagnosticsCopyStatus.Contains("脱敏", StringComparison.Ordinal));
        vm.About.CloseDiagnosticsPreviewCommand.Execute(null);
        Assert.IsFalse(vm.About.HasDiagnosticsPreview);

        var logsDir = Path.Combine(_dir, "logs");
        Directory.CreateDirectory(logsDir);
        await File.WriteAllTextAsync(Path.Combine(logsDir, "attoy.log"), "live");
        await File.WriteAllTextAsync(Path.Combine(logsDir, "attoy.1.log"), "rotated");
        await File.WriteAllTextAsync(Path.Combine(logsDir, "crash-1.log"), "crash");
        await File.WriteAllTextAsync(Path.Combine(logsDir, "keep.txt"), "keep");
        vm.About.ClearApplicationLogsCommand.Execute(null);
        Assert.IsFalse(File.Exists(Path.Combine(logsDir, "attoy.log")));
        Assert.IsFalse(File.Exists(Path.Combine(logsDir, "attoy.1.log")));
        Assert.IsFalse(File.Exists(Path.Combine(logsDir, "crash-1.log")));
        Assert.IsTrue(File.Exists(Path.Combine(logsDir, "keep.txt")));
        Assert.IsTrue(vm.About.DiagnosticsCopyStatus.Contains("3", StringComparison.Ordinal));

        var oldLog = Path.Combine(logsDir, "old.log");
        await File.WriteAllTextAsync(oldLog, "old");
        File.SetLastWriteTimeUtc(oldLog, DateTime.UtcNow.AddDays(-60));
        vm.About.LogRetentionDaysText = "29";
        Assert.IsFalse(File.Exists(oldLog));
        StringAssert.Contains(vm.StatusMessage, "立即清理");

        AppLog.ClearRecentErrors();
        Assert.IsFalse(vm.About.HasRecentErrors);
        StringAssert.Contains(vm.About.ReleaseNotes, "Attoy");
        StringAssert.Contains(vm.About.ReleaseNotes, AppVersion.Value);
        StringAssert.Contains(vm.About.ReleaseNotes, "批次 14");
        Assert.IsTrue(PinyinSearch.Matches("管理面板", "glmb"));
        Assert.AreEqual("guanli", PinyinSearch.Full("管理"));
        Assert.IsTrue(PinyinSearch.Full("密钥").StartsWith("miyao", StringComparison.Ordinal));
        Assert.AreEqual("myl", PinyinSearch.Initials("密钥链"));
    }

    [TestMethod]
    public async Task Privacy_mask_host_overrides_and_password_background_notification_are_wired()
    {
        var hosts = new HostCatalog(_store);
        var host = hosts.Add(new Host
        {
            Label = "prod-server", Address = "10.0.0.1", Port = 2222, User = "alice", Protocol = HostProtocol.Ssh,
            AutoLinksOverride = true, SixelEnabledOverride = false,
        });
        var page = new HostsPageViewModel(hosts);
        page.SetPrivacyMask(true);
        var item = page.Hosts.Single(h => h.Id == host.Id);
        Assert.IsTrue(item.PrivacyMask);
        Assert.AreNotEqual("prod-server", item.Label);
        StringAssert.Contains(item.Label, "•");
        Assert.AreEqual("••••••", item.AddressLine);
        Assert.AreEqual("•••", item.UserLine);
        page.SetPrivacyMask(false);
        item = page.Hosts.Single(h => h.Id == host.Id);
        Assert.AreEqual("prod-server", item.Label);
        Assert.AreEqual("10.0.0.1:2222", item.AddressLine);

        // Host editor loads and saves tri-state overrides.
        page.SelectedHost = page.Hosts.First(h => h.Id == host.Id);
        Assert.AreEqual("on", page.SelectedAutoLinksOverride.Value);
        Assert.AreEqual("off", page.SelectedSixelOverride.Value);
        page.SelectedSixelOverride = page.SixelOverrideOptions.First(o => o.Value == "on");
        page.SelectedAutoLinksOverride = page.AutoLinksOverrideOptions.First(o => o.Value == string.Empty);
        Assert.IsTrue(page.SaveCommand.CanExecute(null));
        page.SaveCommand.Execute(null);
        var saved = hosts.Get(host.Id)!;
        Assert.IsNull(saved.AutoLinksOverride);
        Assert.IsTrue(saved.SixelEnabledOverride);

        var ssh = new SshTerminalViewModel(saved with { AutoLinksOverride = false, SixelEnabledOverride = false },
            new Attoy.Protocols.Ssh.SshConnectOptions { Host = "10.0.0.1", Port = 2222, User = "alice" },
            TerminalPreferences.Default with { AutoDetectLinks = true, SixelAdvertise = true });
        Assert.IsFalse(ssh.Preferences.AutoDetectLinks);
        Assert.IsFalse(ssh.Preferences.SixelAdvertise);
        ssh.Close();

        // Main window applies privacy mask at startup and when the setting changes.
        _settings.Set("privacy_mask", true);
        using var store2 = ConfigStore.Open(Path.Combine(_dir, "main.db"));
        var settings2 = new SettingsService(store2);
        settings2.Set("privacy_mask", true);
        var hosts2 = new HostCatalog(store2);
        hosts2.Add(host with { Label = "masked-host", Address = "192.168.1.9", Port = 22 });
        using var services = new AppServices(store2, settings2, hosts2, _dir);
        using var main = new MainWindowViewModel(services, notifier: new RecordingNotifier());
        main.SelectCommand.Execute("hosts");
        var hostsPage = (HostsPageViewModel)main.CurrentPage;
        Assert.IsTrue(hostsPage.PrivacyMaskEnabled);
        Assert.IsTrue(hostsPage.Hosts.All(h => h.PrivacyMask));
        var settingEvents = new List<string>();
        using var settingSub = services.Events.Subscribe<AppSettingChangedEvent>(ev => settingEvents.Add(ev.Key));
        main.SelectCommand.Execute("settings");
        var settingsPage = (SettingsPageViewModel)main.CurrentPage;
        settingsPage.General.ShowTerminalRtt = true;
        CollectionAssert.Contains(settingEvents, "show_terminal_rtt");
        settingsPage.About.PrivacyMask = false;
        Assert.IsFalse(hostsPage.PrivacyMaskEnabled);
        Assert.IsTrue(hostsPage.Hosts.All(h => !h.PrivacyMask));

        // Background password prompt sends a notification and never leaks the prompt text.
        var notifier = new RecordingNotifier();
        using var services3 = new AppServices(_store, _settings, hosts, _dir);
        using var main3 = new MainWindowViewModel(services3, notifier: notifier);
        var session = new ProbeSession();
        await main3.OnPasswordPromptDetectedAsync(session, "Password for secret-user:");
        Assert.HasCount(1, notifier.Messages);
        StringAssert.Contains(notifier.Messages[0].Title, "密码");
        Assert.IsFalse(notifier.Messages[0].Body.Contains("secret-user", StringComparison.Ordinal));
    }

    [TestMethod]
    public void Terminal_sixel_images_cursor_blocks_instant_triggers_and_vault_parameter_are_real()
    {
        Assert.IsTrue(EditorTextOperations.TryFormatCss("a{content:\"x:y\";/* ; } */color:red}", out var css, out _));
        StringAssert.Contains(css, "content: \"x:y\";");
        StringAssert.Contains(css, "color: red;");
        Assert.IsFalse(EditorTextOperations.TryFormatCss("a{content:\"unterminated}", out _, out var cssError));
        StringAssert.Contains(cssError, "字符串");
        Assert.IsFalse(EditorTextOperations.TryFormatCss("a{/* unclosed}", out _, out var commentError));
        StringAssert.Contains(commentError, "注释");

        // SIXEL advertising and decode gating.
        var da1On = new TerminalEmulator(20, 5) { SixelAdvertise = true };
        da1On.Feed("\x1b[c"u8);
        Assert.AreEqual("\x1b[?1;2;4c", Encoding.ASCII.GetString(da1On.TakeResponses()));
        da1On.Feed("\x1bPq#0;2;100;0;0~\x1b\\"u8);
        Assert.HasCount(1, da1On.InlineImages);
        var da1Off = new TerminalEmulator(20, 5) { SixelAdvertise = false };
        da1Off.Feed("\x1b[c"u8);
        Assert.AreEqual("\x1b[?1;2c", Encoding.ASCII.GetString(da1Off.TakeResponses()));
        da1Off.Feed("\x1bPq#0;2;100;0;0~\x1b\\"u8);
        Assert.IsEmpty(da1Off.InlineImages);

        // Kitty raw RGB/RGBA decoding, iTerm2 cell metrics, ID/capital-D deletes and scroll cleanup.
        var images = new TerminalImageState();
        var rgb = Convert.ToBase64String(new byte[] { 255, 0, 0, 0, 255, 0, 0, 0, 255, 255, 255, 255 });
        Assert.IsTrue(images.FeedApc($"Gf=24,a=T,i=7,s=2,v=2,c=3,r=2,m=0;{rgb}", 10, 4));
        var kitty = images.Images[0];
        Assert.AreEqual(7, kitty.Id);
        Assert.AreEqual(3, kitty.CellsWide);
        Assert.AreEqual(2, kitty.CellsHigh);
        var kittyRgba = kitty.Rgba!;
        Assert.HasCount(16, kittyRgba);
        Assert.AreEqual((byte)255, kittyRgba[0]);
        Assert.AreEqual((byte)0, kittyRgba[1]);
        Assert.AreEqual((byte)0, kittyRgba[2]);
        Assert.AreEqual((byte)255, kittyRgba[3]);
        Assert.AreEqual((byte)0, kittyRgba[4]);
        Assert.AreEqual((byte)255, kittyRgba[5]);

        Assert.IsTrue(images.FeedOsc1337("File=inline=1;width=4;height=3:" + Convert.ToBase64String(Encoding.UTF8.GetBytes("abc")), 2, 1));
        Assert.AreEqual("iterm2", images.Images[^1].Protocol);
        Assert.AreEqual(4, images.Images[^1].CellsWide);
        Assert.AreEqual(3, images.Images[^1].CellsHigh);
        Assert.IsTrue(images.FeedOsc1337("File=inline=1:" + Convert.ToBase64String(new byte[] { 0xFF, 0xD8, 0xFF, 0x00 })));
        Assert.AreEqual("jpeg", images.Images[^1].Format);

        Assert.IsTrue(images.FeedApc("Gf=24,a=T,i=8,s=1,v=1,m=0;" + Convert.ToBase64String(new byte[] { 1, 2, 3 })));
        Assert.IsTrue(images.FeedApc("Ga=d,i=7"));
        Assert.IsTrue(images.Images.Where(image => image.Protocol == "kitty").All(image => image.Id != 7));
        Assert.IsTrue(images.Images.Any(image => image.Id == 8));
        Assert.IsTrue(images.FeedApc("Ga=D"));
        Assert.IsTrue(images.Images.All(image => image.Protocol != "kitty"));
        var shiftState = new TerminalImageState();
        Assert.IsTrue(shiftState.FeedApc($"Gf=24,a=T,i=9,s=1,v=1,m=0;{Convert.ToBase64String(new byte[] { 1, 2, 3 })}", 10, 0));
        shiftState.ShiftRows(4);
        Assert.AreEqual(6, shiftState.Images[0].Row);
        shiftState.ShiftRows(200);
        Assert.IsEmpty(shiftState.Images);

        // Inline image scaling and DECSCUSR rendering resolution.
        Assert.AreEqual((40.0, 60.0), TerminalControl.ComputeInlineImageSize(100, 100, 4, 3, 10, 20, 80, 24));
        var widthOnly = TerminalControl.ComputeInlineImageSize(200, 100, 5, 0, 10, 20, 80, 24);
        Assert.AreEqual(50.0, widthOnly.Width);
        Assert.AreEqual(25.0, widthOnly.Height);
        var clamped = TerminalControl.ComputeInlineImageSize(1000, 1000, 0, 0, 10, 20, 10, 5);
        Assert.IsLessThanOrEqualTo(100.0, clamped.Width);
        Assert.IsLessThanOrEqualTo(100.0, clamped.Height);
        Assert.AreEqual("block", TerminalControl.ResolveCursorShape(2, false, "bar", out var blink));
        Assert.IsFalse(blink);
        Assert.AreEqual("block", TerminalControl.ResolveCursorShape(1, false, "bar", out blink));
        Assert.IsTrue(blink);
        Assert.AreEqual("underline", TerminalControl.ResolveCursorShape(4, false, "block", out blink));
        Assert.IsFalse(blink);
        Assert.AreEqual("bar", TerminalControl.ResolveCursorShape(5, false, "block", out blink));
        Assert.IsTrue(blink);
        Assert.AreEqual("block", TerminalControl.ResolveCursorShape(4, true, "block", out blink));
        Assert.IsFalse(blink);

        // Command block ranges move with scrollback trimming and are cleared explicitly.
        var engine = new TerminalEmulator(20, 3, scrollbackLimit: 2);
        engine.Feed("\x1b]133;A\u0007$ \x1b]133;C\u0007cmd\r\n"u8);
        for (var i = 0; i < 4; i++) engine.Feed(Encoding.UTF8.GetBytes($"line{i}\r\n"));
        engine.Feed("\x1b]133;D;0\u0007"u8);
        Assert.HasCount(1, engine.CommandBlockRanges);
        var initialStart = engine.CommandBlockRanges[0].StartRow;
        for (var i = 0; i < 4; i++) engine.Feed(Encoding.UTF8.GetBytes($"more{i}\r\n"));
        Assert.IsLessThan(initialStart, engine.CommandBlockRanges[0].StartRow);
        engine.Feed("\x1b[3J"u8);
        Assert.AreNotEqual(initialStart, engine.CommandBlockRanges.FirstOrDefault().StartRow);
        engine.ClearCommandBlocks();
        Assert.IsEmpty(engine.CommandBlockRanges);

        // Trigger instant vs line-buffered semantics and vault parameter validation.
        var instantRule = new TriggerRule { Id = "instant", Name = "instant", Pattern = "READY", Instant = true,
            Actions = [new TriggerAction { Kind = TriggerActionKind.HighlightText, Text = "READY" }] };
        var lineRule = new TriggerRule { Id = "line", Name = "line", Pattern = "DONE",
            Actions = [new TriggerAction { Kind = TriggerActionKind.HighlightLine, Text = "DONE" }] };
        var triggerEngine = new TriggerEngine([instantRule, lineRule]);
        Assert.HasCount(1, triggerEngine.Process("s", "READY", instantOnly: true));
        Assert.IsEmpty(triggerEngine.Process("s", "READY", instantOnly: false));
        Assert.HasCount(1, triggerEngine.Process("s", "DONE", instantOnly: false));
        Assert.IsEmpty(triggerEngine.Process("s", "DONE", instantOnly: true));

        var reject = TriggerValidator.Validate(new TriggerRule { Name = "bad", Pattern = "x",
            Actions = [new TriggerAction { Kind = TriggerActionKind.SetTitle, Text = "vault", VaultParameter = true }] });
        Assert.IsNotEmpty(reject);
        var accept = TriggerValidator.Validate(new TriggerRule { Name = "ok", Pattern = "x",
            Actions = [new TriggerAction { Kind = TriggerActionKind.SendText, Text = "vault", VaultParameter = true }] });
        Assert.IsEmpty(accept);

        var session = new ProbeSession();
        session.TriggerEngine = new TriggerEngine([instantRule, lineRule]);
        var fired = new List<TriggerFiring>();
        var highlights = new List<(string Text, bool WholeLine)>();
        session.TriggerFired += firing => fired.Add(firing);
        session.TriggerHighlightRequested += (text, whole) => highlights.Add((text, whole));
        session.Feed("REA");
        Assert.IsEmpty(fired);
        session.Feed("DY");
        Assert.IsEmpty(fired);
        session.Feed("READY");
        Assert.HasCount(1, fired);
        Assert.AreEqual("instant", fired[0].Rule.Id);
        session.Feed("DO");
        Assert.HasCount(1, fired);
        session.Feed("NE\n");
        Assert.HasCount(2, fired);
        Assert.AreEqual("line", fired[1].Rule.Id);
        session.RequestTriggerHighlight("x", true);
        Assert.HasCount(1, highlights);
        session.Close();

        // MainWindow trigger actions: highlight and vault parameter resolution.
        var vault = VaultStore.OpenOrCreate(Path.Combine(_dir, "vault.json"), new MemoryKeyStore());
        vault.SetSecret("greet", "secret-token");
        var triggers = new TriggerCatalog(_store);
        triggers.Add(new TriggerRule { Name = "send", Pattern = "PING", Actions = [new TriggerAction { Kind = TriggerActionKind.SendText, Text = "greet", VaultParameter = true }] });
        triggers.Add(new TriggerRule { Name = "hl", Pattern = "WARN", Instant = true, Actions = [new TriggerAction { Kind = TriggerActionKind.HighlightText, Text = "WARN" }] });
        using var services = new AppServices(_store, _settings, new HostCatalog(_store), _dir, vault);
        using var main = new MainWindowViewModel(services);
        var probe = new ProbeSession();
        var highlightRequested = 0;
        probe.TriggerHighlightRequested += (_, _) => highlightRequested++;
        main.Workspace.AddTab(probe);
        probe.Feed("PING\n");
        Assert.IsTrue(probe.Sent.Any(bytes => Encoding.UTF8.GetString(bytes).Contains("secret-token", StringComparison.Ordinal)));
        probe.Feed("WARN\n");
        Assert.AreEqual(1, highlightRequested);
        main.Workspace.CloseAll();
    }

    [TestMethod]
    public void Editor_syntax_cache_css_markdown_merge_auto_diff_and_atomic_upload_are_wired()
    {
        Assert.AreEqual("markdown", EditorLanguageCatalog.Detect("README.md"));
        Assert.AreEqual("markdown", CodeSyntaxHighlighter.NormalizeLanguage("MD"));
        var cache = new CodeSyntaxHighlighter.IncrementalSyntaxCache();
        cache.Update("/* start\nstill comment\n*/\ncode()", "javascript");
        var lineTokens = cache.TokensForLine(1);
        Assert.IsTrue(lineTokens.Any(token => token.Kind == CodeTokenKind.Comment));
        cache.Update("/* start\nstill comment\n*/\ncode2()", "javascript");
        Assert.IsTrue(cache.TokensForLine(1).Any(token => token.Kind == CodeTokenKind.Comment));
        Assert.IsTrue(cache.TokensForLine(3).Any(token => token.Text.Contains("code2", StringComparison.Ordinal)));
        cache.Update("// comment\nstill code\n*/\ncode2()", "javascript");
        Assert.IsFalse(cache.TokensForLine(1).All(token => token.Kind == CodeTokenKind.Comment));
        cache.Update("- item **bold** `code` [x](https://example.com)\n# Heading", "markdown");
        Assert.IsTrue(cache.TokensForLine(1).Any(token => token.Kind == CodeTokenKind.Keyword));

        var merge = ConflictMergeService.ThreeWayMerge("a\nb\nc\nd\n", "A\nb\nc\nd\n", "a\nb\nc\nD\n");
        Assert.AreEqual(0, merge.Conflicts);
        Assert.AreEqual("A\nb\nc\nD\n", merge.Merged);
        var conflict = ConflictMergeService.ThreeWayMerge("a\nb\nc\n", "a\nX\nc\n", "a\nY\nc\n");
        Assert.AreEqual(1, conflict.Conflicts);
        StringAssert.Contains(conflict.Merged, "<<<<<<< local");
        StringAssert.Contains(conflict.Merged, "=======");
        StringAssert.Contains(conflict.Merged, ">>>>>>> remote");

        // Markdown block source lines, HTML sections, and anchor-based scroll mapping.
        var sourceLines = new List<int>();
        var blocks = MarkdownParser.Parse("# Title\n\nparagraph\n\n- item", sourceLines);
        Assert.HasCount(blocks.Count, sourceLines);
        Assert.AreEqual(0, sourceLines[0]);
        Assert.IsTrue(sourceLines.Skip(1).All(line => line > 0));
        var html = MarkdownParser.Parse("<h2>Heading</h2>\n<p>hello <b>world</b></p>\n<blockquote>quote</blockquote>");
        var htmlBlock = html.OfType<MarkdownHtmlBlock>().Single();
        Assert.IsNotNull(htmlBlock.Sections);
        Assert.IsTrue(htmlBlock.Sections!.Any(section => section.Tag == "h2" && section.HeadingLevel == 2));
        Assert.IsTrue(htmlBlock.Sections!.Any(section => section.Tag == "p"));
        Assert.IsTrue(htmlBlock.Sections!.Any(section => section.Tag == "blockquote"));
        var sections = MarkdownHtmlSanitizer.ParseSections("<ul>\n<li>one</li>\n</ul>\n<ol>\n<li>two</li>\n</ol>\n<hr>");
        Assert.IsTrue(sections.Any(s => s.Tag == "li" && !s.Ordered));
        Assert.IsTrue(sections.Any(s => s.Tag == "li" && s.Ordered));
        Assert.IsTrue(sections.Any(s => s.Tag == "hr"));
        var mapped = MarkdownScrollSync.MapByAnchors(50, [(0, 0), (100, 200), (200, 400)], 200, 400);
        Assert.AreEqual(100, mapped, 0.01);
        Assert.AreEqual(0, MarkdownScrollSync.MapByAnchors(50, [], 0, 100));
        Assert.AreEqual(25, MarkdownScrollSync.MapByAnchors(5, [(0, 0), (10, 50)], 10, 50), 0.01);
        var preview = new MarkdownPreviewViewModel("doc.md", "# A\n\npara\n\n## B");
        Assert.HasCount(preview.Blocks.Count, preview.BlockSourceLines);
        Assert.AreEqual(0, preview.BlockSourceLines[0]);
        Assert.AreEqual(4, preview.BlockSourceLines[^1]);
    }

    [TestMethod]
    public async Task File_editor_preview_auto_diff_merge_error_classification_and_recording_paging_roundtrip()
    {
        var file = Path.Combine(_dir, "edit.txt");
        await File.WriteAllTextAsync(file, "one\ntwo\nthree\n");
        var backend = new LocalFileBackend();
        var vm = new FileEditorViewModel(backend, new FileEntry("edit.txt", file, 0, FileEntryKind.File, "", null));
        await vm.LoadAsync();
        vm.Text = "ONE\ntwo\nthree\n";
        vm.FindText = "two";
        vm.ReplaceText = "TWO";
        vm.PreviewReplaceCommand.Execute(null);
        Assert.IsTrue(vm.ShowReplacePreview);
        Assert.AreEqual(1, vm.ReplacePreviewCount);
        StringAssert.Contains(vm.ReplacePreviewText, "TWO");
        vm.CloseReplacePreviewCommand.Execute(null);
        Assert.IsFalse(vm.ShowReplacePreview);
        await File.WriteAllTextAsync(file, "one\ntwo\nTHREE\n");
        await vm.CheckDiskDiffAsync();
        Assert.IsTrue(vm.HasDiskChanges);
        StringAssert.Contains(vm.AutoDiffStatus, "磁盘已变更");
        await vm.AutoMergeFromDiskAsync();
        Assert.IsFalse(vm.HasDiskChanges);
        StringAssert.Contains(vm.Text, "ONE");
        StringAssert.Contains(vm.Text, "THREE");
        StringAssert.Contains(FileEditorViewModel.ClassifyRemoteSaveError("Permission denied"), "权限");
        StringAssert.Contains(FileEditorViewModel.ClassifyRemoteSaveError("No space left on device"), "空间");
        StringAssert.Contains(FileEditorViewModel.ClassifyRemoteSaveError("Connection reset by peer"), "连接");

        var target = Path.Combine(_dir, "atomic.txt");
        await File.WriteAllTextAsync(target, "old");
        var source = Path.Combine(_dir, "new.txt");
        await File.WriteAllTextAsync(source, "new-content");
        await ((IFileBackend)backend).UploadAtomicAsync(source, target, null);
        Assert.AreEqual("new-content", await File.ReadAllTextAsync(target));
        Assert.IsFalse(Directory.EnumerateFiles(_dir, "*.attoy-part-*").Any());

        var pages = Enumerable.Range(1, 250).ToList();
        var first = CommandHistoryPaging.Slice(pages, 0);
        Assert.AreEqual(250, first.Total);
        Assert.AreEqual(3, first.PageCount);
        Assert.AreEqual(0, first.Page);
        Assert.HasCount(100, first.Items);
        var third = CommandHistoryPaging.Slice(pages, 99);
        Assert.AreEqual(2, third.Page);
        Assert.HasCount(50, third.Items);
        Assert.AreEqual(201, third.Items[0]);

        var recPath = Path.Combine(_dir, "roundtrip.mottyrec");
        using (var recorder = new MottyrecRecorder(recPath, 100, 30))
        {
            recorder.WriteOutput("hello"u8);
            recorder.WriteOutput(" world"u8);
            recorder.WriteResize(120, 40);
        }
        var recording = AsciicastPlayer.Load(recPath);
        Assert.HasCount(2, recording.Events);
        Assert.AreEqual("o", recording.Events[0].Type);
        Assert.AreEqual("hello", recording.Events[0].Data);
        Assert.AreEqual(" world", recording.Events[1].Data);
        Assert.IsLessThanOrEqualTo(recording.Events[1].Time, recording.Events[0].Time);

        var json = Path.Combine(_dir, "sample.json");
        await File.WriteAllTextAsync(json, "{\"ssh\":[{\"name\":\"fs\",\"host\":\"fs.example\",\"port\":2200,\"user\":\"bob\"}]}");
        Assert.AreEqual("finalshell", HostsPageViewModel.DetectImporter(json));
        var yaml = Path.Combine(_dir, "connections.yml");
        await File.WriteAllTextAsync(yaml, "- name: xp\n  host: xp.example\n  port: 2022\n");
        Assert.AreEqual("xpipe", HostsPageViewModel.DetectImporter(yaml));
        var xml = Path.Combine(_dir, "confCons.xml");
        await File.WriteAllTextAsync(xml, "<Connections><Node Name=\"x\" Hostname=\"h\" /></Connections>");
        Assert.AreEqual("mremoteng", HostsPageViewModel.DetectImporter(xml));
        var oldIni = Path.Combine(_dir, "legacy.ini");
        await File.WriteAllTextAsync(oldIni, "[Sessions]\r\nHostname=gb.example\r\nPort=22\r\n");
        var gbkBytes = Encoding.GetEncoding("GB18030").GetBytes("[Sessions]\r\nName=服务器\r\nHostname=gb.example\r\n");
        await File.WriteAllBytesAsync(oldIni, gbkBytes);
        StringAssert.Contains(ImportUtil.ReadAllText(oldIni), "服务器");
        StringAssert.Contains(ImportUtil.ReadAllText(oldIni), "gb.example");

        var hostPage = new HostsPageViewModel(new HostCatalog(_store));
        Assert.IsTrue(hostPage.ImporterOptions.Any(o => o.Id == "mremoteng"));
        Assert.IsTrue(hostPage.ImporterOptions.Any(o => string.IsNullOrEmpty(o.Id)));
        Assert.IsFalse(hostPage.ImporterRequiresPassword("uniterm", oldIni));
    }

    [TestMethod]
    public void Highlight_reorder_builtin_toggle_colors_and_trigger_ui_options_persist_rules()
    {
        var highlights = new HighlightCatalog(_store);
        var triggers = new TriggerCatalog(_store);
        var hosts = new HostCatalog(_store);
        var host = hosts.Add(new Host { Label = "h1", Address = "host1.example", Port = 22, User = "u", Protocol = HostProtocol.Ssh, Group = "prod" });
        var first = highlights.Add(new HighlightRule { Name = "first", Pattern = "AAA", Color = "yellow", Priority = 10 });
        var second = highlights.Add(new HighlightRule { Name = "second", Pattern = "BBB", Color = "red", Priority = 20 });
        var vm = new SettingsPageViewModel(_settings, _ => { }, highlights: highlights, triggers: triggers, hosts: hosts);
        Assert.HasCount(2, vm.Automation.HighlightRules);
        Assert.IsTrue(vm.Automation.ReorderHighlightRule(first.Id, second.Id));
        var ordered = highlights.List();
        Assert.AreEqual(first.Id, ordered[0].Id);
        Assert.IsFalse(vm.Automation.ReorderHighlightRule("missing", second.Id));
        Assert.IsGreaterThanOrEqualTo(10, vm.Automation.HighlightBuiltins.Count);
        var builtin = vm.Automation.HighlightBuiltins[0];
        builtin.IsEnabled = false;
        CollectionAssert.Contains(_settings.Get<List<string>>("highlight_disabled_builtins")!, builtin.Id);
        builtin.IsEnabled = true;
        Assert.IsEmpty(_settings.Get<List<string>>("highlight_disabled_builtins")!);

        vm.Automation.HighlightColor = "cyan";
        Assert.AreEqual("cyan", vm.Automation.SelectedHighlightColorOption!.Value);
        // Selecting the preset updates the hex value and brush.
        vm.Automation.SelectedHighlightColorOption = vm.Automation.HighlightColorOptions.First(o => o.Value == "red");
        Assert.AreEqual("red", vm.Automation.HighlightColor);
        Assert.IsNotNull(vm.Automation.HighlightColorBrush);

        vm.Automation.TriggerName = "scope";
        vm.Automation.TriggerPattern = "OK";
        vm.Automation.TriggerRegex = false;
        vm.Automation.TriggerInstant = true;
        vm.Automation.TriggerOncePerSession = true;
        vm.Automation.TriggerCooldownText = "5";
        vm.Automation.SelectedTriggerAction = vm.Automation.TriggerActionOptions.First(o => o.Value == TriggerActionKind.RunCommand);
        vm.Automation.TriggerActionText = "echo ok";
        vm.Automation.TriggerActionDelayText = "120";
        vm.Automation.TriggerActionVaultParameter = true;
        vm.Automation.SelectedTriggerHost = vm.Automation.TriggerHostOptions.First(o => o.Value == host.Id);
        vm.Automation.TriggerHostGroup = "prod";
        vm.Automation.AddTriggerRuleCommand.Execute(null);
        var rule = triggers.List().Single();
        Assert.IsTrue(rule.Instant);
        Assert.IsTrue(rule.OncePerSession);
        Assert.AreEqual(5, rule.CooldownSeconds);
        Assert.AreEqual(host.Id, rule.HostId);
        Assert.AreEqual("prod", rule.HostGroup);
        Assert.AreEqual(120, rule.Actions[0].DelayMs);
        Assert.IsTrue(rule.Actions[0].VaultParameter);
        Assert.AreEqual(TriggerActionKind.RunCommand, rule.Actions[0].Kind);
    }

    [TestMethod]
    public async Task Remembered_directories_snippet_shortcut_refresh_ai_note_mentions_and_inline_accept_work()
    {
        var rememberedDir = Path.Combine(_dir, "remembered");
        Directory.CreateDirectory(rememberedDir);
        _settings.Set("remembered_directories", new Dictionary<string, string> { ["local"] = rememberedDir });
        var workspace = new TerminalWorkspaceViewModel(settings: _settings);
        var local = workspace.CreateLocalSession(null);
        Assert.AreEqual(rememberedDir, local.LaunchOptions?.Directory);
        local.Close();
        var explicitDir = Path.Combine(_dir, "explicit");
        Directory.CreateDirectory(explicitDir);
        var explicitSession = workspace.CreateLocalSession(new Attoy.App.Services.AppLaunchOptions { Directory = explicitDir });
        Assert.AreEqual(explicitDir, explicitSession.LaunchOptions?.Directory);
        explicitSession.Close();

        var change = new Change { Writer = "test" };
        change.Put.Add(new RecordEntry
        {
            Kind = RecordKinds.Note, Id = "note-1",
            Payload = JsonSerializer.SerializeToUtf8Bytes(new { title = "Runbook", content = "restart service" }),
        });
        _store.Commit(change);
        var hosts = new HostCatalog(_store);
        using var services = new AppServices(_store, _settings, hosts, _dir);
        using var main = new MainWindowViewModel(services);
        Assert.IsTrue(AiNoteContextProvider.ListNoteTitles(_store).Contains("Runbook"));
        var targets = main.GetAiMentionTargets();
        Assert.IsTrue(targets.Any(target => target.Id == "note:Runbook" && target.Kind == "笔记"));
        var mentions = AiMentionParser.FindMentions("please use @note:Runbook", targets);
        Assert.HasCount(1, mentions);
        Assert.AreEqual("note:Runbook", mentions[0].Id);

        var probe = new ProbeSession();
        main.Workspace.AddTab(probe);
        probe.Sent.Clear();
        probe.Feed("\x1b]7;file://host/srv/app\x07");
        main.Workspace.CloseAll();
        var stored = _settings.Get<Dictionary<string, string>>("remembered_directories");
        Assert.AreEqual("/srv/app", stored["local"]);

        // Snippet changes refresh the palette/shortcut commands immediately.
        main.SelectCommand.Execute("snippets");
        var snippetsPage = (SnippetsPageViewModel)main.CurrentPage;
        snippetsPage.BeginNewCommand.Execute(null);
        snippetsPage.Name = "Deploy";
        snippetsPage.Command = "deploy --prod";
        snippetsPage.Shortcut = "CtrlOrCmd+Alt+D";
        snippetsPage.SaveCommand.Execute(null);
        Assert.IsTrue(main.Commands.All.Any(command => command.Title.Contains("Deploy", StringComparison.Ordinal) && command.DefaultGesture == "CtrlOrCmd+Alt+D"));
        main.SelectCommand.Execute("snippets");
        var saved = snippetsPage.Snippets.Single();
        snippetsPage.SelectedSnippet = saved;
        snippetsPage.Shortcut = "CtrlOrCmd+Alt+E";
        snippetsPage.SaveCommand.Execute(null);
        Assert.IsTrue(main.Commands.All.Any(command => command.Title.Contains("Deploy", StringComparison.Ordinal) && command.DefaultGesture == "CtrlOrCmd+Alt+E"));
        Assert.AreEqual(1, main.Commands.All.Count(command => command.Id.StartsWith("snippet.", StringComparison.Ordinal)));

        // Inline suggestion acceptance sends the suffix through the input channel.
        var control = new TerminalControl { Terminal = new TerminalEmulator(20, 5), InlineSuggestion = " status" };
        var sent = new List<byte[]>();
        control.Input += bytes => sent.Add(bytes);
        Assert.IsTrue(control.TryAcceptInlineSuggestion());
        Assert.AreEqual(" status", Encoding.UTF8.GetString(sent.Single()));
        Assert.IsFalse(control.TryAcceptInlineSuggestion());

        // AI run state changes are observable while a request is in flight.
        using var store2 = ConfigStore.Open(Path.Combine(_dir, "ai-state.db"));
        var catalog = new AiProviderCatalog(store2);
        catalog.Add(new AiProvider { Name = "fake", Endpoint = "https://ai.example/v1", Model = "m" });
        var ai = new AiAssistantViewModel(catalog, null, new EchoClient());
        var states = new List<string>();
        ai.RunStateChanged += states.Add;
        ai.InputText = "hello";
        await ai.SendCommand.ExecuteAsync(null);
        CollectionAssert.Contains(states, "运行中");
        CollectionAssert.Contains(states, "空闲");
        ai.InputText = "queued";
        Assert.IsTrue(ai.QueueMessage("follow"));
        Assert.AreEqual(1, ai.InboxCount);
        Assert.IsTrue(ai.HasInbox);
        ai.RevokeSessionApprovalsCommand.Execute(null);
        StringAssert.Contains(ai.StatusMessage, "撤销");
        main.Workspace.CloseAll();
    }

    private sealed class EchoClient : IAiProviderClient
    {
        public Task<AiChatResponse> CompleteAsync(AiProvider provider, string? apiKey, IReadOnlyList<AiChatMessage> messages,
            IReadOnlyList<AiToolDefinition>? tools = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AiChatResponse("ok", 1, 1));
    }

    [TestMethod]
    public async Task Ai_cli_scripted_real_process_discovery_and_codex_reasoning_levels_work()
    {
        // Codex none/minimal levels must reach the planner instead of being dropped early.
        var workspace = Path.Combine(_dir, "planner-b14");
        Directory.CreateDirectory(workspace);
        foreach (var effort in new[] { "none", "minimal", "high" })
        {
            var plan = AiCliLaunchPlanner.Plan(new AiCliLaunchRequest
            {
                AdapterId = "codex", ExecutablePath = "/bin/true", WorkspaceRoot = workspace,
                Prompt = "hi", ReasoningEffort = effort, HomeDirectory = _dir,
            });
            var expected = "model_reasoning_effort=\"" + effort + "\"";
            Assert.IsTrue(plan.Arguments.Contains(expected), $"missing {expected} in {string.Join(' ', plan.Arguments)}");
        }

        if (OperatingSystem.IsWindows()) return;
        var script = Path.Combine(_dir, "fake-opencode");
        await File.WriteAllTextAsync(script, "#!/bin/sh\nif [ \"$1\" = \"models\" ]; then printf 'vendor/scripted-one\\nvendor/scripted-two\\n'; exit 0; fi\nexit 2\n");
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var discovered = await AiCliModelService.DiscoverAsync("opencode", script, TimeSpan.FromSeconds(5));
        Assert.IsTrue(discovered.FromCli, discovered.Message);
        CollectionAssert.AreEqual(new[] { "default", "vendor/scripted-one", "vendor/scripted-two" }, discovered.Models.ToList());

        // A failing process falls back to recommendations with an explicit failure message.
        var failing = Path.Combine(_dir, "fake-fail");
        await File.WriteAllTextAsync(failing, "#!/bin/sh\nexit 7\n");
        File.SetUnixFileMode(failing, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var failed = await AiCliModelService.DiscoverAsync("opencode", failing, TimeSpan.FromSeconds(5));
        Assert.IsFalse(failed.FromCli);
        StringAssert.Contains(failed.Message, "exit 7");
        Assert.IsNotEmpty(failed.Models);
    }
}
