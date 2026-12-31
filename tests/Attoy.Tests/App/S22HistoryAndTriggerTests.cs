using System.Text;
using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.Core.History;
using Attoy.Core.Hosts;
using Attoy.Core.Records;
using Attoy.Core.Settings;
using Attoy.Core.Triggers;
using Attoy.Infrastructure.Storage;

namespace Attoy.Tests.App;

[TestClass]
public sealed class CommandHistoryTests
{
    private string _dir = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-history-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public void Store_adds_dedupes_searches_clears_and_bounds()
    {
        var store = new CommandHistoryStore(Path.Combine(_dir, "history.json"), maxEntries: 100);
        store.Add("git status", "web");
        store.Add("docker ps", "web");
        store.Add("git status", "web");
        Assert.AreEqual(2, store.Count);
        Assert.AreEqual("git status", store.Search()[0].Command);
        Assert.HasCount(1, store.Search("docker"));
        store.Add("git status", "db");
        Assert.AreEqual(3, store.Count);
        Assert.HasCount(2, store.Search("git"));
        store.Clear();
        Assert.AreEqual(0, store.Count);
        for (var i = 0; i < 150; i++) store.Add("cmd " + i, "s");
        Assert.AreEqual(100, store.Count);
        Assert.IsNotNull(store.Search()[0].Command);
    }

    [TestMethod]
    public void Completion_suggest_builtin_history_prefix_and_last_line()
    {
        var builtin = CommandCompletionService.Suggest("git ch");
        Assert.IsTrue(builtin.Any(c => c.Text == "git checkout " && c.Suffix == "eckout "));
        var history = CommandCompletionService.Suggest("docker co", ["docker compose ps", "docker compose up -d", "ls"]);
        Assert.IsTrue(history.Any(c => c.Source == "历史" && c.Text == "docker compose ps"));
        Assert.IsTrue(history.Any(c => c.Text == "docker compose up -d"));
        Assert.IsEmpty(CommandCompletionService.Suggest(""));
        Assert.IsEmpty(CommandCompletionService.Suggest("zzzz-no-such"));
        Assert.AreEqual("git st", CommandCompletionService.LastLine("echo hi\r\ngit st"));
        Assert.IsEmpty(CommandCompletionService.Suggest("git status"));
    }

    private sealed class FakeSession : TerminalSessionViewModel
    {
        public FakeSession() : base(TerminalPreferences.Default) { }
        public override string Title => "fake";
        public override string Subtitle => "fake";
        public List<byte[]> Sent { get; } = [];
        public override Task StartAsync() => Task.CompletedTask;
        public override Task SendInputAsync(byte[] data) { TrackInput(data); Sent.Add(data); return Task.CompletedTask; }
        public override void Resize(int columns, int rows) { }
        public override void Close() { StopRecording(); StopOutputLogging(); }
        public string InputLine => CurrentInputLine;
        public void Feed(string text) => FeedAndRedraw(Encoding.UTF8.GetBytes(text));
        public void Type(string text) => _ = SendInputAsync(Encoding.UTF8.GetBytes(text));
    }

    [TestMethod]
    public void Session_tracks_current_input_line_and_submitted_commands()
    {
        var session = new FakeSession();
        var submitted = new List<string>();
        session.CommandSubmitted += c => submitted.Add(c);
        session.Type("git sta");
        Assert.AreEqual("git sta", session.InputLine);
        session.Type("\x7f\x7b"); // backspace removes last char -> not printable? '\x7b' is '{' technically
        // Track logic: backspace removes 'a', then '{' appended
        Assert.AreEqual("git st{", session.InputLine);
        session.Type("\r");
        Assert.HasCount(1, submitted);
        Assert.AreEqual("git st{", submitted[0]);
        Assert.AreEqual(string.Empty, session.InputLine);
    }
}

[TestClass]
public sealed class OutputTriggerTests
{
    private string _dir = null!;
    private ConfigStore _store = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-trigger-" + Guid.NewGuid().ToString("N"));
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
    public void Catalog_validates_and_import_export_roundtrips()
    {
        var catalog = new TriggerCatalog(_store);
        Assert.ThrowsExactly<TriggerValidationException>(() => catalog.Add(new TriggerRule { Name = "", Pattern = "x", Actions = [new TriggerAction { Kind = TriggerActionKind.Notify, Text = "x" }] }));
        Assert.ThrowsExactly<TriggerValidationException>(() => catalog.Add(new TriggerRule { Name = "bad", Pattern = "(", IsRegex = true, Actions = [new TriggerAction { Kind = TriggerActionKind.Notify, Text = "x" }] }));
        var saved = catalog.Add(new TriggerRule
        {
            Name = "fail",
            Pattern = "ERROR (\\d+)",
            IsRegex = true,
            OncePerSession = true,
            CooldownSeconds = 5,
            Actions = [new TriggerAction { Kind = TriggerActionKind.SendText, Text = "log \\1", AppendEnter = true }],
        });
        Assert.HasCount(1, catalog.List());
        var json = TriggerImportExport.ExportJson(catalog.List());
        var parsed = TriggerImportExport.Parse(json);
        Assert.HasCount(1, parsed.Rules);
        Assert.AreEqual(TriggerActionKind.SendText, parsed.Rules[0].Actions[0].Kind);

        var iTerm2 = TriggerImportExport.Parse("""[{"name":"notify","regularExpression":"build done","action":"Post Notification","parameter":"Build finished","partial":true}]""");
        Assert.HasCount(1, iTerm2.Rules);
        Assert.AreEqual("build done", iTerm2.Rules[0].Pattern);
        Assert.AreEqual(TriggerActionKind.Notify, iTerm2.Rules[0].Actions[0].Kind);
        Assert.IsTrue(iTerm2.Rules[0].Instant);

        catalog.Update(saved with { Name = "renamed" }, catalog.GetRevision(saved.Id)!);
        Assert.AreEqual("renamed", catalog.Get(saved.Id)!.Name);
        catalog.Delete(saved.Id);
        Assert.IsEmpty(catalog.List());
    }

    [TestMethod]
    public void Engine_matches_capture_groups_once_and_cooldown()
    {
        var rules = new[]
        {
            new TriggerRule
            {
                Id = "t1", Name = "error", Pattern = "ERROR (\\d+)", IsRegex = true,
                Actions = [new TriggerAction { Kind = TriggerActionKind.SendText, Text = "code=\\1" }],
            },
            new TriggerRule
            {
                Id = "t2", Name = "once", Pattern = "ONCE", IsRegex = false, OncePerSession = true,
                Actions = [new TriggerAction { Kind = TriggerActionKind.Notify, Text = "once-fired" }],
            },
            new TriggerRule
            {
                Id = "t3", Name = "cool", Pattern = "COOL", IsRegex = false, CooldownSeconds = 60,
                Actions = [new TriggerAction { Kind = TriggerActionKind.Notify, Text = "cool" }],
            },
        };
        var engine = new TriggerEngine(rules);
        var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var first = engine.Process("s1", "prefix ERROR 42 suffix", now);
        Assert.HasCount(1, first);
        Assert.AreEqual("code=42", first[0].Text);
        Assert.IsNotEmpty(engine.Process("s1", "ONCE", now));
        Assert.IsEmpty(engine.Process("s1", "ONCE", now));
        Assert.IsNotEmpty(engine.Process("s2", "ONCE", now));
        Assert.IsNotEmpty(engine.Process("s1", "COOL", now));
        Assert.IsEmpty(engine.Process("s1", "COOL", now.AddSeconds(30)));
        Assert.IsNotEmpty(engine.Process("s1", "COOL", now.AddSeconds(61)));
        Assert.AreEqual("a\nbZZ", TriggerEngine.Expand("a\\nb\\0", ["ZZ"]));
    }

    private sealed class FakeSession : TerminalSessionViewModel
    {
        public FakeSession() : base(TerminalPreferences.Default) { }
        public override string Title => "fake";
        public override string Subtitle => "fake";
        public List<string> Inputs { get; } = [];
        public override Task StartAsync() => Task.CompletedTask;
        public override Task SendInputAsync(byte[] data)
        {
            TrackInput(data);
            var text = Encoding.UTF8.GetString(data);
            if (!string.IsNullOrEmpty(text)) Inputs.Add(text);
            return Task.CompletedTask;
        }
        public override void Resize(int columns, int rows) { }
        public override void Close() { StopRecording(); StopOutputLogging(); }
        public void Feed(string text) => FeedAndRedraw(Encoding.UTF8.GetBytes(text));
        public void Type(string text) => _ = SendInputAsync(Encoding.UTF8.GetBytes(text));
    }

    [TestMethod]
    public void Settings_page_manages_triggers_and_session_fires_actions_through_mainwindow()
    {
        var catalog = new TriggerCatalog(_store);
        var settings = new SettingsService(_store);
        var vm = new SettingsPageViewModel(settings, _ => { }, triggers: catalog);
        var changed = 0;
        vm.Automation.TriggerRulesChanged += () => changed++;
        vm.Automation.TriggerName = "title";
        vm.Automation.TriggerPattern = "READY";
        vm.Automation.TriggerRegex = false;
        vm.Automation.SelectedTriggerAction = vm.Automation.TriggerActionOptions.First(o => o.Value == TriggerActionKind.SetTitle);
        vm.Automation.TriggerActionText = "ready-title";
        vm.Automation.AddTriggerRuleCommand.Execute(null);
        Assert.HasCount(1, vm.Automation.TriggerRules);
        Assert.AreEqual(1, changed);
        var exportPath = Path.Combine(_dir, "triggers.json");
        vm.Automation.ExportTriggerRules(exportPath);
        Assert.IsTrue(File.Exists(exportPath));
        vm.Automation.SelectedTriggerRule = vm.Automation.TriggerRules[0];
        vm.Automation.DeleteTriggerRuleCommand.Execute(null);
        Assert.IsEmpty(vm.Automation.TriggerRules);
        vm.Automation.ImportTriggerRules(exportPath);
        Assert.HasCount(1, vm.Automation.TriggerRules);

        var services = new AppServices(_store, settings, new HostCatalog(_store), _dir);
        using var main = new MainWindowViewModel(services);
        var session = new FakeSession();
        main.Workspace.AddTab(session);
        session.Feed("booting... READY\n");
        Assert.AreEqual("ready-title", session.CustomTitle);
        Assert.IsTrue(File.Exists(Path.Combine(_dir, "session-log.db")));
        main.Workspace.CloseAll();
        services.Dispose();
    }
}
