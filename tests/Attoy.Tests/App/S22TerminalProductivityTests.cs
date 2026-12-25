using System.Text;
using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.Core.Highlights;
using Attoy.Core.Records;
using Attoy.Core.Settings;
using Attoy.Infrastructure.Storage;
using Attoy.Protocols.Local;
using Attoy.Terminal;
using TerminalEmulator = Attoy.Terminal.TerminalEmulator;

namespace Attoy.Tests.App;

[TestClass]
public sealed class ShellIntegrationTests
{
    [TestMethod]
    public void Emulator_emits_osc133_prompt_command_and_finish_events()
    {
        var term = new TerminalEmulator(80, 10);
        var prompts = 0;
        var started = 0;
        var exits = new List<int?>();
        term.PromptStarted += () => prompts++;
        term.CommandStarted += () => started++;
        term.CommandFinished += code => exits.Add(code);
        Assert.IsFalse(term.AtShellPrompt);
        term.Feed(Encoding.UTF8.GetBytes("\x1b]133;A\x07prompt$ \x1b]133;B\x07"));
        Assert.IsTrue(term.AtShellPrompt);
        Assert.AreEqual(1, prompts);
        term.Feed(Encoding.UTF8.GetBytes("\x1b]133;C\x07output\r\n\x1b]133;D;7\x07"));
        Assert.IsFalse(term.AtShellPrompt);
        Assert.AreEqual(1, started);
        Assert.HasCount(1, exits);
        Assert.AreEqual(7, exits[0]);
        term.Feed(Encoding.UTF8.GetBytes("\x1b]133;A\x07"));
        Assert.IsTrue(term.AtShellPrompt);
        Assert.AreEqual(2, prompts);
    }

    [TestMethod]
    public void Local_bash_and_zsh_integration_inject_private_hooks_and_clean_up()
    {
        if (OperatingSystem.IsWindows()) Assert.Inconclusive("Unix shell integration test");
        var bash = new LocalShellInfo("bash", "Bash", "/bin/bash", ["-l"]);
        var env = new Dictionary<string, string>(StringComparer.Ordinal);
        Assert.IsTrue(ShellIntegrationSetup.TryApply(bash, ["-l"], env, out var updatedShell, out var updatedArgs, out var setup));
        try
        {
            Assert.AreEqual("bash", updatedShell.Id);
            Assert.IsTrue(updatedArgs.Contains("--rcfile"));
            var rc = updatedArgs[updatedArgs.ToList().IndexOf("--rcfile") + 1];
            Assert.IsTrue(File.Exists(rc));
            var text = File.ReadAllText(rc);
            StringAssert.Contains(text, "133;A");
            StringAssert.Contains(text, "133;C");
            StringAssert.Contains(text, "OSC7" == "x" ? "" : "]7;file://");
            var dir = Path.GetDirectoryName(rc)!;
            setup.Dispose();
            Assert.IsFalse(Directory.Exists(dir));
        }
        finally { setup.Dispose(); }

        var zsh = new LocalShellInfo("zsh", "Zsh", "/bin/zsh", ["-l"]);
        var zEnv = new Dictionary<string, string>(StringComparer.Ordinal);
        Assert.IsTrue(ShellIntegrationSetup.TryApply(zsh, ["-l"], zEnv, out _, out _, out var zSetup));
        try
        {
            Assert.IsTrue(zEnv.ContainsKey("ZDOTDIR"));
            Assert.IsTrue(File.Exists(Path.Combine(zEnv["ZDOTDIR"], ".zshrc")));
            StringAssert.Contains(File.ReadAllText(Path.Combine(zEnv["ZDOTDIR"], ".zshrc")), "__attoy_precmd");
        }
        finally { zSetup.Dispose(); }
    }

    [TestMethod]
    public void Input_compatibility_detects_and_normalizes_fullwidth_and_smart_quotes()
    {
        var text = "cd\u3000/tmp\uFF0Ddir \u201Cfoo\u201D \u2018bar\u2019";
        var issues = InputCompatibility.Analyze(text);
        Assert.HasCount(6, issues);
        Assert.IsTrue(issues.Any(i => i.Name == "全角空格"));
        Assert.IsTrue(issues.Any(i => i.Name == "全角减号"));
        Assert.IsTrue(issues.Any(i => i.Name == "智能双引号"));
        Assert.IsTrue(issues.Any(i => i.Name == "智能单引号"));
        Assert.AreEqual("cd /tmp-dir \"foo\" 'bar'", InputCompatibility.Normalize(text));
        Assert.IsEmpty(InputCompatibility.Analyze("cd /tmp && echo 'ok'"));
    }
}

[TestClass]
public sealed class HighlightRuleTests
{
    private string _dir = null!;
    private ConfigStore _store = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-highlight-" + Guid.NewGuid().ToString("N"));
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
    public void Catalog_validates_color_regex_and_crud()
    {
        var catalog = new HighlightCatalog(_store);
        Assert.ThrowsExactly<HighlightValidationException>(() => catalog.Add(new HighlightRule { Name = "bad", Pattern = "x", Color = "notacolor" }));
        Assert.ThrowsExactly<HighlightValidationException>(() => catalog.Add(new HighlightRule { Name = "bad", Pattern = "(", IsRegex = true }));
        var saved = catalog.Add(new HighlightRule { Name = "ERROR", Pattern = "ERROR", Color = "red", Priority = 5 });
        Assert.HasCount(1, catalog.List());
        var updated = catalog.Update(saved with { Color = "#112233" }, catalog.GetRevision(saved.Id)!);
        Assert.AreEqual("#112233", catalog.Get(updated.Id)!.Color);
        catalog.Delete(saved.Id);
        Assert.IsEmpty(catalog.List());
    }

    [TestMethod]
    public void Import_export_json_and_pipe_text_and_duplicate_detection()
    {
        var rules = new[]
        {
            new HighlightRule { Name = "err", Pattern = "ERROR", Color = "red", IsRegex = false },
            new HighlightRule { Name = "ip", Pattern = @"\d+\.\d+\.\d+\.\d+", Color = "#00ff00", IsRegex = true },
        };
        var json = HighlightRuleImportExport.ExportJson(rules);
        var parsed = HighlightRuleImportExport.Parse(json);
        Assert.HasCount(2, parsed.Rules);
        Assert.AreEqual(0, parsed.Skipped);

        var pipe = HighlightRuleImportExport.Parse("WARN|yellow\n^\\(\\d+\\)|red|regex\nbad|notacolor");
        Assert.HasCount(2, pipe.Rules);
        Assert.AreEqual(1, pipe.Skipped);
        Assert.IsTrue(pipe.Rules.Any(r => r.IsRegex));
        Assert.IsTrue(pipe.Rules.Any(r => r.Color == "yellow"));
    }

    [TestMethod]
    public void Engine_matches_builtin_and_custom_rules_without_overlap()
    {
        var custom = new[]
        {
            new HighlightRule { Name = "ERROR", Pattern = "ERROR", Color = "#FF0000", Priority = 10 },
            new HighlightRule { Name = "TODO", Pattern = "TODO", Color = "cyan", Priority = 20 },
        };
        var highlighter = HighlightRuleService.Create(custom);
        var matches = highlighter.FindMatches("2026-12-25 10:00:00 ERROR TODO 10.0.0.1 https://example.com");
        Assert.IsGreaterThanOrEqualTo(4, matches.Count);
        var error = matches.First(m => m.Start == 20);
        Assert.AreEqual(new TerminalRgb(0xFF, 0, 0), error.Color);
        var todo = matches.First(m => m.Start == 26);
        Assert.AreEqual(new TerminalRgb(0x06, 0xB6, 0xD4), todo.Color);
        Assert.IsTrue(matches.Any(m => m.Length > 10));

        var plain = new TerminalHighlighter([new TerminalHighlightRule("abc", false, false, new TerminalRgb(1, 2, 3))]);
        var found = plain.FindMatches("xxABCxxabc");
        Assert.HasCount(2, found);
        Assert.AreEqual(2, found[0].Start);
    }

    [TestMethod]
    public void Settings_page_adds_deletes_and_imports_highlight_rules()
    {
        var catalog = new HighlightCatalog(_store);
        var settingsService = new SettingsService(_store);
        var vm = new SettingsPageViewModel(settingsService, _ => { }, highlights: catalog);
        var changed = 0;
        vm.HighlightRulesChanged += () => changed++;
        vm.HighlightName = "TODO";
        vm.HighlightPattern = "TODO";
        vm.HighlightColor = "cyan";
        vm.AddHighlightRuleCommand.Execute(null);
        Assert.HasCount(1, vm.HighlightRules);
        Assert.AreEqual(1, changed);
        StringAssert.Contains(vm.HighlightStatusMessage, "已添加");
        var path = Path.Combine(_dir, "rules.json");
        vm.ExportHighlightRules(path);
        Assert.IsTrue(File.Exists(path));
        vm.SelectedHighlightRule = vm.HighlightRules[0];
        vm.DeleteHighlightRuleCommand.Execute(null);
        Assert.IsEmpty(vm.HighlightRules);
        vm.ImportHighlightRules(path);
        Assert.HasCount(1, vm.HighlightRules);
    }
}

[TestClass]
public sealed class OutputLogAndCommandBlockTests
{
    private string _dir = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-outlog-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public void Logger_writes_timestamps_and_rotates_and_strips_ansi()
    {
        var path = Path.Combine(_dir, "out.log");
        using (var logger = new TerminalOutputLogger(path, maxBytes: 4096, timestamp: true))
        {
            logger.Append("\x1b[32mhello\x1b[0m\nworld\n");
            for (var i = 0; i < 120; i++) logger.Append("line " + i + " ----------------------------------------------\n");
        }
        Assert.IsTrue(File.Exists(path));
        var text = File.ReadAllText(path);
        Assert.DoesNotContain("\u001b", text);
        Assert.IsGreaterThanOrEqualTo(1, Directory.GetFiles(_dir, "out.log.*").Length);
        StringAssert.Contains(File.ReadAllText(Path.Combine(_dir, "out.log.1")), "[");
        Assert.AreEqual("hello\nworld", TerminalOutputLogger.StripAnsi("\x1b[32mhello\x1b[0m\nworld"));
    }

    private sealed class FakeSession : TerminalSessionViewModel
    {
        public FakeSession() : base(TerminalPreferences.Default) { }
        public override string Title => "fake";
        public override string Subtitle => "fake";
        public override Task StartAsync() => Task.CompletedTask;
        public override Task SendInputAsync(byte[] data) { TrackInput(data); return Task.CompletedTask; }
        public override void Resize(int columns, int rows) { }
        public override void Close() => StopOutputLogging();
        public void Type(string text) => _ = SendInputAsync(Encoding.UTF8.GetBytes(text));
        public void Feed(string text) => FeedAndRedraw(Encoding.UTF8.GetBytes(text));
    }

    [TestMethod]
    public void Session_captures_command_blocks_and_writes_output_log()
    {
        var session = new FakeSession();
        var logPath = Path.Combine(_dir, "session.log");
        session.StartOutputLogging(logPath);
        Assert.IsTrue(session.IsOutputLogging);
        session.Type("echo hi\r");
        session.Feed("\x1b]133;A\x07$ \x1b]133;B\x07\x1b]133;C\x07");
        session.Feed("hi\r\n\x1b]133;D;0\x07");
        Assert.HasCount(1, session.CommandBlocks);
        var block = session.LastCommandBlock!;
        Assert.AreEqual("echo hi", block.Command);
        Assert.AreEqual("hi", block.Output.Trim());
        Assert.AreEqual(0, block.ExitCode);
        session.Feed("\x1b[31mred\x1b[0m\n");
        session.StopOutputLogging();
        Assert.IsFalse(session.IsOutputLogging);
        var log = File.ReadAllText(logPath);
        StringAssert.Contains(log, "hi");
        StringAssert.Contains(log, "red");
        Assert.DoesNotContain("\u001b", log);
    }
}
