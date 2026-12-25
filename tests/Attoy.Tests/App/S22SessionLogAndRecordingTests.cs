using System.Text;
using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.Core.Hosts;
using Attoy.Core.Records;
using Attoy.Core.Settings;
using Attoy.Infrastructure.Logging;
using Attoy.Infrastructure.Storage;

namespace Attoy.Tests.App;

[TestClass]
public sealed class SessionLogTests
{
    private string _dir = null!;
    private SessionLogStore _store = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-sessionlog-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _store = new SessionLogStore(Path.Combine(_dir, "session-log.db"));
    }

    [TestCleanup]
    public void Cleanup()
    {
        _store.Dispose();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public void Store_records_query_search_inputs_end_clear()
    {
        var started = DateTimeOffset.UtcNow.AddSeconds(-5);
        var id1 = _store.StartSession("ssh", "prod-web", "host_1", "10.0.0.8", "deploy", "Ssh", started);
        var id2 = _store.StartSession("local", "本地终端", protocol: "local", startedAt: started.AddSeconds(1));
        _store.AppendInput(id1, "ls -la", started.AddSeconds(1));
        _store.AppendInput(id1, "df -h", started.AddSeconds(2));
        _store.EndSession(id1, "关闭会话", started.AddSeconds(3));
        Assert.AreEqual(2, _store.Count());
        var query = _store.Query("prod");
        Assert.HasCount(1, query);
        Assert.AreEqual("prod-web", query[0].Label);
        Assert.AreEqual(2, query[0].InputCount);
        Assert.IsNotNull(query[0].EndedAt);
        Assert.IsGreaterThanOrEqualTo(2000, query[0].DurationMs);
        Assert.IsEmpty(_store.Query("no-such"));
        Assert.HasCount(2, _store.GetInputs(id1));
        Assert.AreEqual("ls -la", _store.GetInputs(id1)[0].Text);
        Assert.IsEmpty(_store.GetInputs(id2));
        _store.Clear();
        Assert.AreEqual(0, _store.Count());
    }

    [TestMethod]
    public void Page_vm_filters_selects_inputs_and_clears()
    {
        var id = _store.StartSession("ssh", "prod-web", "host_1", "10.0.0.8", "deploy", "Ssh");
        _store.AppendInput(id, "uname -a");
        _store.EndSession(id, "关闭会话");
        var vm = new SessionLogsPageViewModel(_store);
        Assert.HasCount(1, vm.Entries);
        vm.SelectedEntry = vm.Entries[0];
        Assert.HasCount(1, vm.Inputs);
        StringAssert.Contains(vm.Inputs[0].Text, "uname");
        vm.SearchQuery = "missing";
        Assert.IsEmpty(vm.Entries);
        vm.SearchQuery = "";
        Assert.HasCount(1, vm.Entries);
        vm.RequestClearCommand.Execute(null);
        Assert.IsTrue(vm.IsClearConfirming);
        vm.ConfirmClearCommand.Execute(null);
        Assert.IsEmpty(vm.Entries);
        Assert.AreEqual(0, _store.Count());
    }
}

[TestClass]
public sealed class RecordingTests
{
    private string _dir = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-recording-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private sealed class FakeSession : TerminalSessionViewModel
    {
        public FakeSession() : base(TerminalPreferences.Default) { }
        public override string Title => "fake";
        public override string Subtitle => "fake";
        public override Task StartAsync() => Task.CompletedTask;
        public override Task SendInputAsync(byte[] data) { TrackInput(data); return Task.CompletedTask; }
        public override void Resize(int columns, int rows) { Engine.Resize(columns, rows); RecordResize(columns, rows); }
        public override void Close() { StopRecording(); StopOutputLogging(); }
        public void Feed(string text) => FeedAndRedraw(Encoding.UTF8.GetBytes(text));
        public void Type(string text) => _ = SendInputAsync(Encoding.UTF8.GetBytes(text));
    }

    [TestMethod]
    public void Asciicast_recorder_and_player_roundtrip_ignores_bad_event_lines()
    {
        var path = Path.Combine(_dir, "test.cast");
        using (var recorder = new AsciicastRecorder(path, 80, 24, "demo"))
        {
            recorder.WriteOutput(Encoding.UTF8.GetBytes("hello "));
            recorder.WriteResize(100, 30);
            recorder.WriteOutput(Encoding.UTF8.GetBytes("\x1b[32mworld\x1b[0m\r\n"));
        }
        var lines = File.ReadAllLines(path).ToList();
        lines.Insert(2, "not-json");
        File.WriteAllLines(path, lines);
        var recording = AsciicastPlayer.Load(path);
        Assert.AreEqual(80, recording.Width);
        Assert.AreEqual(24, recording.Height);
        Assert.AreEqual("demo", recording.Title);
        Assert.HasCount(3, recording.Events);
        Assert.AreEqual("o", recording.Events[0].Type);
        Assert.IsTrue(recording.Events.Any(e => e.Type == "r" && e.Data == "100x30"));
        Assert.IsGreaterThanOrEqualTo(0, recording.Duration);

        var bad = Path.Combine(_dir, "bad.cast");
        File.WriteAllText(bad, "{\"version\":1,\"width\":80,\"height\":24}\n");
        Assert.ThrowsExactly<InvalidDataException>(() => AsciicastPlayer.Load(bad));
    }

    [TestMethod]
    public void Session_recording_integration_and_mainwindow_toggle()
    {
        var dir = Path.Combine(_dir, "app");
        Directory.CreateDirectory(dir);
        using var store = ConfigStore.Open(Path.Combine(dir, "config.db"));
        var services = new AppServices(store, new SettingsService(store), new HostCatalog(store), dir);
        using var vm = new MainWindowViewModel(services);
        var session = new FakeSession();
        vm.Workspace.AddTab(session);
        session.Feed("before");
        vm.ToggleRecording();
        Assert.IsTrue(session.IsRecording);
        session.Feed("during\x1b[31mred\x1b[0m");
        session.Resize(100, 30);
        vm.ToggleRecording();
        Assert.IsFalse(session.IsRecording);
        var recording = AsciicastPlayer.Load(session.RecordingPath);
        Assert.IsTrue(recording.Events.Any(e => e.Type == "o" && e.Data.Contains("during")));
        Assert.IsTrue(recording.Events.Any(e => e.Type == "r" && e.Data == "100x30"));
        Assert.IsFalse(recording.Events.Any(e => e.Data.Contains("before")));
        vm.ToggleOutputLogging();
        Assert.IsTrue(session.IsOutputLogging);
        vm.ToggleOutputLogging();
        Assert.IsFalse(session.IsOutputLogging);
        services.Dispose();
    }

    [TestMethod]
    public void Main_window_session_log_lifecycle_and_input_capture()
    {
        var dir = Path.Combine(_dir, "app2");
        Directory.CreateDirectory(dir);
        using var store = ConfigStore.Open(Path.Combine(dir, "config.db"));
        var settings = new SettingsService(store);
        settings.Set("session_log_input", true);
        var services = new AppServices(store, settings, new HostCatalog(store), dir);
        using var vm = new MainWindowViewModel(services);
        Assert.IsTrue(vm.FilteredNavItems.Any(i => i.Id == "session-logs"));
        var session = new FakeSession();
        vm.Workspace.AddTab(session);
        session.Type("echo hi\r");
        session.Feed("hi\r\n");
        var logs = services.SessionLogs.Query();
        Assert.HasCount(1, logs);
        Assert.AreEqual("fake", logs[0].Label);
        Assert.AreEqual(1, logs[0].InputCount);
        Assert.HasCount(1, services.SessionLogs.GetInputs(logs[0].Id));
        vm.Workspace.CloseAll();
        var ended = services.SessionLogs.Query();
        Assert.HasCount(1, ended);
        Assert.IsNotNull(ended[0].EndedAt);
        services.Dispose();
    }
}
