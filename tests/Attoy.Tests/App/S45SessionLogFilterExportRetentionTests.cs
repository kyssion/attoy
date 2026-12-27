using System.Text.Json;
using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.Core.History;
using Attoy.Core.Logging;
using Attoy.Core.Settings;
using Attoy.Infrastructure.Logging;
using Attoy.Infrastructure.Storage;

namespace Attoy.Tests.App;

[TestClass]
public sealed class S45SessionLogFilterExportRetentionTests
{
    private string _dir = null!;
    private SessionLogStore _store = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-s45-session-log-" + Guid.NewGuid().ToString("N"));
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
    public void Store_query_filters_by_kind_state_and_search_combined()
    {
        var now = DateTimeOffset.UtcNow;
        var sshEnded = _store.StartSession("ssh", "prod-web", "host_1", "10.0.0.8", "deploy", "Ssh", now.AddMinutes(-5));
        _store.EndSession(sshEnded, "关闭会话", now.AddMinutes(-4));
        var sshOpen = _store.StartSession("ssh", "prod-db", "host_2", "10.0.0.9", "admin", "Ssh", now.AddMinutes(-3));
        _store.StartSession("local", "本地终端", protocol: "local", startedAt: now.AddMinutes(-2));
        Assert.HasCount(3, _store.Query());
        Assert.HasCount(2, _store.Query(kind: "ssh"));
        Assert.HasCount(1, _store.Query(kind: "local"));
        Assert.HasCount(1, _store.Query(ended: true));
        Assert.HasCount(2, _store.Query(ended: false));
        Assert.HasCount(1, _store.Query("prod-db", kind: "ssh", ended: false));
        Assert.HasCount(0, _store.Query("prod-db", ended: true));
        Assert.HasCount(0, _store.Query("missing", kind: "ssh"));
        Assert.HasCount(1, _store.Query(kind: "local", ended: false));
    }

    [TestMethod]
    public void Store_prunes_sessions_older_than_cutoff_and_their_inputs()
    {
        var now = DateTimeOffset.UtcNow;
        var old = _store.StartSession("ssh", "old-host", startedAt: now.AddDays(-10));
        _store.AppendInput(old, "old command");
        var recent = _store.StartSession("ssh", "recent-host", startedAt: now.AddDays(-2));
        _store.AppendInput(recent, "recent command");
        var removed = _store.PruneOlderThan(now.AddDays(-7));
        Assert.AreEqual(1, removed);
        Assert.AreEqual(1, _store.Count());
        var remaining = _store.Query().Single();
        Assert.AreEqual("recent-host", remaining.Label);
        Assert.IsEmpty(_store.GetInputs(old));
        Assert.HasCount(1, _store.GetInputs(recent));
        Assert.AreEqual(0, _store.PruneOlderThan(now.AddDays(-30)));
    }

    [TestMethod]
    public void Session_log_export_escapes_csv_and_serializes_json_with_optional_inputs()
    {
        var entries = new List<SessionLogEntry>
        {
            new()
            {
                Id = "ses_1", Kind = "ssh", HostId = "host_1", Label = "prod,\"web\"\nline", Address = "10.0.0.8",
                User = "deploy", Protocol = "Ssh", StartedAt = new DateTimeOffset(2026, 12, 27, 10, 0, 0, TimeSpan.Zero),
                EndedAt = new DateTimeOffset(2026, 12, 27, 10, 5, 0, TimeSpan.Zero), DurationMs = 300000,
                CloseReason = "关闭会话", InputCount = 1,
            },
        };
        var csv = SessionLogExport.ExportCsv(entries);
        StringAssert.StartsWith(csv, "id,kind,hostId,label,address,user,protocol,startedAt,endedAt,durationMs,closeReason,inputCount\n");
        StringAssert.Contains(csv, "\"prod,\"\"web\"\"\nline\"");
        StringAssert.EndsWith(csv, "关闭会话,1\n");

        var jsonWithoutInputs = SessionLogExport.ExportJson(entries);
        using (var doc = JsonDocument.Parse(jsonWithoutInputs))
        {
            var item = doc.RootElement[0];
            Assert.AreEqual("ses_1", item.GetProperty("id").GetString());
            Assert.AreEqual("prod,\"web\"\nline", item.GetProperty("label").GetString());
            Assert.AreEqual(JsonValueKind.Null, item.GetProperty("inputs").ValueKind);
        }
        var jsonWithInputs = SessionLogExport.ExportJson(entries, id => id == "ses_1"
            ? [new SessionLogInput { SessionId = id, Timestamp = entries[0].StartedAt.AddSeconds(1), Text = "uname -a" }]
            : []);
        using (var doc = JsonDocument.Parse(jsonWithInputs))
        {
            var inputs = doc.RootElement[0].GetProperty("inputs");
            Assert.AreEqual(JsonValueKind.Array, inputs.ValueKind);
            Assert.AreEqual("uname -a", inputs[0].GetProperty("text").GetString());
        }
    }

    [TestMethod]
    public void Session_log_page_vm_filters_and_exports_current_view()
    {
        var now = DateTimeOffset.UtcNow;
        var sshEnded = _store.StartSession("ssh", "prod-web", "host_1", "10.0.0.8", "deploy", "Ssh", now.AddMinutes(-5));
        _store.AppendInput(sshEnded, "uname -a");
        _store.EndSession(sshEnded, "关闭会话", now.AddMinutes(-4));
        var sshOpen = _store.StartSession("ssh", "prod-db", "host_2", "10.0.0.9", "admin", "Ssh", now.AddMinutes(-3));
        _store.StartSession("local", "本地终端", protocol: "local", startedAt: now.AddMinutes(-2));

        var vm = new SessionLogsPageViewModel(_store);
        Assert.HasCount(3, vm.Entries);
        vm.SelectedKindFilter = vm.KindFilterOptions.Single(o => o.Value == "ssh");
        Assert.HasCount(2, vm.Entries);
        vm.SelectedStateFilter = vm.StateFilterOptions.Single(o => o.Value == "open");
        Assert.HasCount(1, vm.Entries);
        Assert.AreEqual("prod-db", vm.Entries[0].Label);
        vm.SelectedStateFilter = vm.StateFilterOptions.Single(o => o.Value == "ended");
        Assert.HasCount(1, vm.Entries);
        Assert.AreEqual("prod-web", vm.Entries[0].Label);
        vm.IncludeInputsInExport = true;
        var jsonPath = Path.Combine(_dir, "export.json");
        Assert.IsTrue(vm.ExportJson(jsonPath));
        StringAssert.Contains(vm.StatusMessage, "JSON");
        using (var doc = JsonDocument.Parse(File.ReadAllText(jsonPath)))
        {
            Assert.AreEqual(1, doc.RootElement.GetArrayLength());
            Assert.AreEqual("uname -a", doc.RootElement[0].GetProperty("inputs")[0].GetProperty("text").GetString());
        }
        var csvPath = Path.Combine(_dir, "export.csv");
        Assert.IsTrue(vm.ExportCsv(csvPath));
        StringAssert.Contains(vm.StatusMessage, "CSV");
        StringAssert.Contains(File.ReadAllText(csvPath), "prod-web");
        Assert.IsFalse(vm.ExportCsv(Path.Combine(_dir, "missing-dir", "bad", "x.csv")));
        StringAssert.Contains(vm.StatusMessage, "导出会话日志失败");

        vm.SelectedKindFilter = vm.KindFilterOptions.Single(o => o.Value == "all");
        vm.SelectedStateFilter = vm.StateFilterOptions.Single(o => o.Value == "all");
        Assert.HasCount(3, vm.Entries);
    }

    [TestMethod]
    public void Retention_setting_persists_validates_search_and_coordinator_prunes_on_start()
    {
        using var config = ConfigStore.Open(Path.Combine(_dir, "config.db"));
        var settings = new SettingsService(config);
        Assert.AreEqual(0, settings.GetInt("session_log_retention_days"));
        var vm = new SettingsPageViewModel(settings, _ => { });
        vm.SessionLogRetentionDaysText = "30";
        Assert.AreEqual(30, settings.GetInt("session_log_retention_days"));
        vm.SessionLogRetentionDaysText = "3651";
        Assert.AreEqual(30, settings.GetInt("session_log_retention_days"));
        StringAssert.Contains(vm.StatusMessage, "0–3650");
        vm.SearchQuery = "会话日志保留";
        Assert.AreEqual("terminal", vm.SelectedCategory!.Id);
        var item = vm.FilteredSettingItems.First(entry => entry.Title == "会话日志保留天数 / 输入时间线");
        vm.SelectSettingItemCommand.Execute(item);
        Assert.AreEqual("automation", vm.TerminalSubpage.Value);
        vm.ResetCurrentCategory();
        Assert.AreEqual(0, settings.GetInt("session_log_retention_days"));

        var oldId = _store.StartSession("ssh", "old-retention", startedAt: DateTimeOffset.UtcNow.AddDays(-20));
        _store.StartSession("ssh", "recent-retention", startedAt: DateTimeOffset.UtcNow);
        settings.Set("session_log_retention_days", 7);
        var history = new CommandHistoryStore(Path.Combine(_dir, "history.json"));
        _ = new SessionLogCoordinator(_store, settings, history);
        Assert.AreEqual(1, _store.Count());
        Assert.AreEqual("recent-retention", _store.Query().Single().Label);
        Assert.IsEmpty(_store.GetInputs(oldId));
    }
}
