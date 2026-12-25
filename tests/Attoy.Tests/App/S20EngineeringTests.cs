using System.Text;
using Attoy.App.Services;
using Attoy.Core.Hosts;
using Attoy.Core.Records;
using Attoy.Core.Settings;
using Attoy.Infrastructure.Storage;
using Attoy.Terminal;
using Avalonia.Input;
using TerminalEmulator = Attoy.Terminal.TerminalEmulator;

namespace Attoy.Tests.App;

[TestClass]
[DoNotParallelize]
public sealed class ObservabilityAndDiagnosticsTests
{
    private string _dir = null!;
    private ConfigStore _store = null!;
    private AppServices _services = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-s20-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _store = ConfigStore.Open(Path.Combine(_dir, "config.db"));
        _services = new AppServices(_store, new SettingsService(_store), new HostCatalog(_store), _dir);
        _services.Hosts.Add(new Host { Label = "prod", Address = "10.0.0.8", Port = 22, User = "deploy" });
    }

    [TestCleanup]
    public void Cleanup()
    {
        _services.Dispose();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public void AppLog_redacts_secrets_rotates_and_records_crash()
    {
        var logDir = Path.Combine(_dir, "logtest");
        Directory.CreateDirectory(logDir);
        AppLog.Initialize(logDir, maxBytes: 4096);
        logDir = AppLog.LogDirectory!;
        AppLog.Info("test", "connect password=supersecret token: abc123 https://alice:topsecret@example.com/path");
        AppLog.Info("test", "-----BEGIN OPENSSH PRIVATE KEY-----\nAAAAsecretkeybody\n-----END OPENSSH PRIVATE KEY-----");
        for (var i = 0; i < 200; i++) AppLog.Info("test", new string('x', 80) + $" line {i}");
        AppLog.Info("test", "after rotation password=stillsecret");
        var recent = AppLog.ReadRecent(500);
        var all = string.Join('\n', recent) + "\n" + string.Join('\n', Directory.GetFiles(logDir).Select(File.ReadAllText));
        Assert.DoesNotContain("supersecret", all);
        Assert.DoesNotContain("abc123", all);
        Assert.DoesNotContain("topsecret", all);
        Assert.DoesNotContain("AAAAsecretkeybody", all);
        Assert.DoesNotContain("stillsecret", all);
        Assert.Contains("***", all);
        Assert.IsGreaterThanOrEqualTo(1, Directory.GetFiles(logDir, "attoy.*.log").Length);
        var crashPath = AppLog.WriteCrash(new InvalidOperationException("boom"), "test");
        Assert.IsNotNull(crashPath);
        Assert.IsTrue(File.Exists(crashPath));
        StringAssert.Contains(File.ReadAllText(crashPath), "Attoy crash report");
    }

    [TestMethod]
    public void Diagnostics_report_contains_summary_and_redacts_logs()
    {
        var logDir = Path.Combine(_dir, "logs");
        Directory.CreateDirectory(logDir);
        AppLog.Initialize(logDir);
        AppLog.Info("ssh", "auth failed password=leakme on 10.0.0.8");
        var report = DiagnosticsService.CreateReport(_services);
        StringAssert.Contains(report, "Attoy Diagnostics Report");
        StringAssert.Contains(report, "Hosts: total=1, ssh=1");
        StringAssert.Contains(report, "Settings: registered=");
        Assert.DoesNotContain("leakme", report);
        var path = DiagnosticsService.WriteReport(_services);
        Assert.IsTrue(File.Exists(path));
        StringAssert.Contains(Path.GetFileName(path), "attoy-diagnostics-");
    }
}

[TestClass]
public sealed class CommandRegistryTests
{
    [TestMethod]
    public void Registry_registers_executes_overrides_and_matches_gestures()
    {
        var registry = new CommandRegistry();
        var count = 0;
        registry.Register(new AppCommand("demo.increment", "Increment", "test", "测试", "CtrlOrCmd+Shift+P", () => count++));
        registry.Register(new AppCommand("demo.blocked", "Blocked", "test", "测试", null, () => count += 100, () => false));
        Assert.IsTrue(registry.TryExecute("demo.increment"));
        Assert.AreEqual(1, count);
        Assert.IsFalse(registry.TryExecute("demo.blocked"));
        Assert.AreEqual(1, count);
        Assert.IsFalse(registry.TryExecute("missing"));

        var modifier = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        Assert.IsTrue(registry.TryExecuteGesture(Key.P, modifier | KeyModifiers.Shift));
        Assert.AreEqual(2, count);
        Assert.IsFalse(registry.TryExecuteGesture(Key.P, modifier));
        Assert.IsTrue(CommandRegistry.TryParseGesture("CtrlOrCmd+1", out var key, out var mods));
        Assert.AreEqual(Key.D1, key);
        Assert.AreEqual(modifier, mods);
        registry.SetGestureOverride("demo.increment", null);
        Assert.AreEqual("CtrlOrCmd+Shift+P", registry.EffectiveGesture("demo.increment"));
    }

    [TestMethod]
    public void Main_window_commands_are_registered_in_registry()
    {
        var dir = Path.Combine(Path.GetTempPath(), "attoy-s20-cmd-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        using var store = ConfigStore.Open(Path.Combine(dir, "config.db"));
        var services = new AppServices(store, new SettingsService(store), new HostCatalog(store), dir);
        using var vm = new Attoy.App.ViewModels.MainWindowViewModel(services);
        Assert.IsTrue(vm.Commands.All.Any(c => c.Id == "app.command_palette"));
        Assert.IsTrue(vm.Commands.All.Any(c => c.Id == "terminal.new_local"));
        Assert.IsTrue(vm.Commands.All.Any(c => c.Id == "app.export_diagnostics"));
        Assert.IsTrue(vm.Commands.TryExecute("terminal.new_local"));
        Assert.HasCount(1, vm.Workspace.Tabs);
        try { Directory.Delete(dir, true); } catch (IOException) { }
    }
}

[TestClass]
public sealed class LocalizationBaselineTests
{
    [TestMethod]
    public void Key_lookup_covers_three_languages_with_fallback()
    {
        Assert.AreEqual("Save", Localization.T("en", "common.save", "保存"));
        Assert.AreEqual("儲存", Localization.T("zh-TW", "common.save", "保存"));
        Assert.AreEqual("保存", Localization.T("zh-CN", "common.save", "保存"));
        Assert.AreEqual("fallback", Localization.T("en", "missing.key", "fallback"));
        Assert.AreEqual("Workspaces", Localization.PageTitle("en", "workspaces", "工作区"));
        Assert.AreEqual("工作區", Localization.PageTitle("zh-TW", "workspaces", "工作区"));
    }
}

[TestClass]
public sealed class PerformanceBaselineTests
{
    [TestMethod]
    public void Terminal_feed_throughput_and_scrollback_stay_bounded()
    {
        var term = new TerminalEmulator(120, 40, scrollbackLimit: 5000);
        var chunk = new StringBuilder();
        for (var i = 0; i < 2000; i++)
            chunk.Append("\x1b[32mINFO\x1b[0m log line ").Append(i).Append(" some payload 0123456789abcdef\r\n");
        var bytes = Encoding.UTF8.GetBytes(chunk.ToString());
        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 8; i++) term.Feed(bytes);
        sw.Stop();
        Assert.IsLessThanOrEqualTo(5000, term.ScrollbackCount);
        Assert.IsGreaterThan(32, term.TotalLines);
        // Conservative sanity budget; actual throughput is reported in docs/performance-baseline.md.
        Assert.IsLessThan(20_000, sw.ElapsedMilliseconds, $"terminal feed took {sw.ElapsedMilliseconds} ms");
        Console.WriteLine($"terminal_feed: {bytes.Length * 8 / 1024.0 / 1024.0:0.00} MiB in {sw.ElapsedMilliseconds} ms");
    }

    [TestMethod]
    public void Config_store_commit_baseline_is_sane()
    {
        var dir = Path.Combine(Path.GetTempPath(), "attoy-perf-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        using var store = ConfigStore.Open(Path.Combine(dir, "config.db"));
        var catalog = new HostCatalog(store);
        var host = catalog.Add(new Host { Label = "perf", Address = "10.0.0.9", Port = 22, User = "u" });
        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 100; i++)
            host = catalog.Update(host with { Notes = "n" + i });
        sw.Stop();
        Assert.IsLessThan(15_000, sw.ElapsedMilliseconds, $"100 commits took {sw.ElapsedMilliseconds} ms");
        Console.WriteLine($"config_commit_100: {sw.ElapsedMilliseconds} ms");
        try { Directory.Delete(dir, true); } catch (IOException) { }
    }
}
