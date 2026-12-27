using System.Text.RegularExpressions;
using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.Core.Hosts;
using Attoy.Core.Settings;
using Attoy.Infrastructure.Storage;

namespace Attoy.Tests.App;

[TestClass]
public sealed class S44OutputLogSettingsTests
{
    private string _dir = null!;
    private ConfigStore _store = null!;
    private SettingsService _settings = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-s44-output-log-" + Guid.NewGuid().ToString("N"));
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

    private sealed class FakeSession : TerminalSessionViewModel
    {
        private readonly bool _sensitive;
        public FakeSession(bool sensitive = false) : base(TerminalPreferences.Default) => _sensitive = sensitive;
        public override bool IsSensitive => _sensitive;
        public override string Title => _sensitive ? "敏感终端" : "测试终端";
        public override string Subtitle => "测试会话";
        public override Task StartAsync() => Task.CompletedTask;
        public override Task SendInputAsync(byte[] data) => Task.CompletedTask;
        public override void Resize(int columns, int rows) { }
        public override void Close() { }
    }

    [TestMethod]
    public void Output_log_settings_persist_validate_search_and_reset()
    {
        Assert.IsFalse(_settings.GetBool("output_log_auto"));
        Assert.AreEqual(string.Empty, _settings.GetString("output_log_directory"));
        Assert.IsFalse(_settings.GetBool("output_log_timestamp"));
        Assert.AreEqual(4, _settings.GetInt("output_log_max_mb"));
        Assert.AreEqual(4, _settings.GetInt("output_log_keep_files"));

        var vm = new SettingsPageViewModel(_settings, _ => { });
        vm.OutputLogAuto = true;
        vm.OutputLogDirectory = "  my-logs  ";
        vm.OutputLogTimestamp = true;
        vm.OutputLogMaxMbText = "16";
        vm.OutputLogKeepFilesText = "8";
        Assert.IsTrue(_settings.GetBool("output_log_auto"));
        Assert.AreEqual("my-logs", _settings.GetString("output_log_directory"));
        Assert.IsTrue(_settings.GetBool("output_log_timestamp"));
        Assert.AreEqual(16, _settings.GetInt("output_log_max_mb"));
        Assert.AreEqual(8, _settings.GetInt("output_log_keep_files"));

        vm.OutputLogMaxMbText = "0";
        Assert.AreEqual(16, _settings.GetInt("output_log_max_mb"));
        StringAssert.Contains(vm.StatusMessage, "1–1024");
        vm.OutputLogMaxMbText = "1025";
        Assert.AreEqual(16, _settings.GetInt("output_log_max_mb"));
        vm.OutputLogKeepFilesText = "33";
        Assert.AreEqual(8, _settings.GetInt("output_log_keep_files"));
        StringAssert.Contains(vm.StatusMessage, "1–32");
        vm.OutputLogDirectory = "bad\ndir";
        Assert.AreEqual("my-logs", _settings.GetString("output_log_directory"));
        StringAssert.Contains(vm.StatusMessage, "控制字符");

        vm.SearchQuery = "输出日志";
        Assert.AreEqual("terminal", vm.SelectedCategory!.Id);
        var item = vm.FilteredSettingItems.First(entry => entry.Title == "自动输出日志 / 目录 / 轮转");
        vm.SelectSettingItemCommand.Execute(item);
        Assert.AreEqual("automation", vm.TerminalSubpage.Value);
        Assert.IsTrue(vm.IsTerminalAutomation);

        vm.ResetCurrentCategory();
        Assert.IsFalse(_settings.GetBool("output_log_auto"));
        Assert.AreEqual(string.Empty, _settings.GetString("output_log_directory"));
        Assert.IsFalse(_settings.GetBool("output_log_timestamp"));
        Assert.AreEqual(4, _settings.GetInt("output_log_max_mb"));
        Assert.AreEqual(4, _settings.GetInt("output_log_keep_files"));
    }

    [TestMethod]
    public void Output_log_planner_resolves_directories_and_unique_timestamped_names()
    {
        var data = Path.Combine(_dir, "data");
        Directory.CreateDirectory(data);
        var defaultDir = OutputLogFilePlanner.ResolveDirectory(data, "  ");
        Assert.AreEqual(Path.Combine(Path.GetFullPath(data), "logs"), defaultDir);
        var relative = OutputLogFilePlanner.ResolveDirectory(data, "custom/logs");
        Assert.AreEqual(Path.Combine(Path.GetFullPath(data), "custom", "logs"), relative);
        var absolutePath = Path.Combine(_dir, "absolute");
        Assert.AreEqual(Path.GetFullPath(absolutePath), OutputLogFilePlanner.ResolveDirectory(data, absolutePath));
        Assert.ThrowsExactly<ArgumentException>(() => OutputLogFilePlanner.ResolveDirectory(data, "bad\ndir"));

        var now = new DateTimeOffset(2026, 12, 27, 15, 4, 5, TimeSpan.FromHours(8));
        var first = OutputLogFilePlanner.NextPath(relative, now);
        Assert.AreEqual(Path.Combine(relative, "terminal-20261227-150405.log"), first);
        File.WriteAllText(first, "one");
        var second = OutputLogFilePlanner.NextPath(relative, now);
        Assert.AreEqual(Path.Combine(relative, "terminal-20261227-150405-2.log"), second);
        File.WriteAllText(second, "two");
        var third = OutputLogFilePlanner.NextPath(relative, now);
        Assert.AreEqual(Path.Combine(relative, "terminal-20261227-150405-3.log"), third);
    }

    [TestMethod]
    public void Output_logger_rotates_according_to_configured_keep_count_and_adds_timestamps()
    {
        var path = Path.Combine(_dir, "logs", "terminal.log");
        using (var logger = new TerminalOutputLogger(path, maxBytes: 5000, timestamp: false, keepFiles: 2))
        {
            logger.Append(new string('A', 5000));
            logger.Append(new string('B', 5000));
            logger.Append(new string('C', 5000));
        }
        Assert.AreEqual(new string('C', 5000), File.ReadAllText(path));
        Assert.AreEqual(new string('B', 5000), File.ReadAllText(path + ".1"));
        Assert.AreEqual(new string('A', 5000), File.ReadAllText(path + ".2"));
        Assert.IsFalse(File.Exists(path + ".3"));

        var stampedPath = Path.Combine(_dir, "logs", "stamped.log");
        using (var logger = new TerminalOutputLogger(stampedPath, timestamp: true))
        {
            logger.Append("hello\nworld\n");
        }
        var lines = File.ReadAllLines(stampedPath);
        Assert.HasCount(2, lines); // hello, world
        Assert.IsTrue(Regex.IsMatch(lines[0], @"^\[\d{2}:\d{2}:\d{2}\.\d{3}\] hello$"));
        Assert.IsTrue(Regex.IsMatch(lines[1], @"^\[\d{2}:\d{2}:\d{2}\.\d{3}\] world$"));
    }

    [TestMethod]
    public void Main_window_auto_starts_output_log_for_normal_sessions_but_skips_sensitive_sessions()
    {
        _settings.Set("output_log_auto", true);
        _settings.Set("output_log_directory", "auto-logs");
        _settings.Set("output_log_timestamp", true);
        _settings.Set("output_log_max_mb", 2);
        _settings.Set("output_log_keep_files", 3);
        var services = new AppServices(_store, _settings, new HostCatalog(_store), _dir);
        using var main = new MainWindowViewModel(services);
        var normal = new FakeSession();
        main.Workspace.AddTab(normal);
        Assert.IsTrue(normal.IsOutputLogging);
        var logDir = OutputLogFilePlanner.ResolveDirectory(_dir, "auto-logs");
        Assert.IsTrue(File.Exists(normal.OutputLogPath));
        Assert.AreEqual(logDir, Path.GetDirectoryName(normal.OutputLogPath));

        var sensitive = new FakeSession(sensitive: true);
        main.Workspace.AddTab(sensitive);
        Assert.IsFalse(sensitive.IsOutputLogging);
        Assert.AreEqual(string.Empty, sensitive.OutputLogPath);
        normal.StopOutputLogging();
    }
}
