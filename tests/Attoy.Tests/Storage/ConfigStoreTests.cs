using System.Text;
using Attoy.Core.Records;
using Attoy.Infrastructure.Storage;

namespace Attoy.Tests.Storage;

[TestClass]
public sealed class ConfigStoreTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.FromUnixTimeMilliseconds(1_800_000_000_000);

    private sealed class TestTimeProvider : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = Start;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private string _dir = null!;
    private string _path = null!;
    private TestTimeProvider _time = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _path = Path.Combine(_dir, "config.db");
        _time = new TestTimeProvider();
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private ConfigStore Open() => ConfigStore.Open(_path, format: 1, time: _time);

    private static byte[] B(string json) => Encoding.UTF8.GetBytes(json);

    private static RecordEntry Entry(string kind, string id, string json) =>
        new() { Kind = kind, Id = id, Payload = B(json) };

    [TestMethod]
    public void Commit_put_load_delete_and_tombstone()
    {
        using var store = Open();
        Assert.AreEqual(2, store.Commit(new Change
        {
            Writer = "tests",
            Put = { Entry(RecordKinds.Setting, "theme", """{"mode":"dark"}"""), Entry(RecordKinds.Host, "h1", """{"name":"one"}""") },
            Local = { ["window"] = B("""{"w":1200}""") },
        }));

        var loaded = store.Load();
        Assert.HasCount(2, loaded.Records);
        Assert.AreEqual("""{"mode":"dark"}""", Encoding.UTF8.GetString(loaded.Records.Single(r => r.Id == "theme").Payload!));
        Assert.AreEqual("""{"w":1200}""", Encoding.UTF8.GetString(loaded.Local["window"]));
        Assert.AreEqual(8, store.Device.Length);

        var stampBefore = store.GetRecord(RecordKinds.Setting, "theme")!.Stamp;
        // Re-writing the same payload does not advance the clock or stamp.
        _time.Now = _time.Now.AddSeconds(5);
        Assert.AreEqual(0, store.Commit(new Change { Put = { Entry(RecordKinds.Setting, "theme", """{"mode":"dark"}""") } }));
        Assert.AreEqual(stampBefore, store.GetRecord(RecordKinds.Setting, "theme")!.Stamp);

        Assert.AreEqual(1, store.Commit(new Change { Delete = { new RecordKey(RecordKinds.Setting, "theme") } }));
        var tombstone = store.GetRecord(RecordKinds.Setting, "theme")!;
        Assert.IsTrue(tombstone.Deleted);
        Assert.IsNull(tombstone.Payload);
        Assert.AreEqual(tombstone.Stamp, store.Records().Single(r => r.Id == "theme").Stamp);
        Assert.HasCount(1, store.Load().Records);
    }

    [TestMethod]
    public void Expected_guards_against_concurrent_edits_and_rolls_back_clock_and_changes()
    {
        using var store = Open();
        var original = B("""{"name":"before"}""");
        store.Commit(new Change { Put = { new RecordEntry { Kind = RecordKinds.Host, Id = "h1", Payload = original } } });
        _time.Now = _time.Now.AddSeconds(10);
        var failedAt = _time.Now;

        var change = new Change
        {
            Put = { Entry(RecordKinds.Host, "h1", """{"name":"mine"}""") },
        };
        change.Expected[new RecordKey(RecordKinds.Host, "h1")] = B("""{"name":"stale"}""");
        Assert.ThrowsExactly<ConfigConflictException>(() => store.Commit(change));
        // Nothing written, clock not advanced by the failed attempt.
        Assert.AreEqual("""{"name":"before"}""", Encoding.UTF8.GetString(store.GetRecord(RecordKinds.Host, "h1")!.Payload!));
        var afterFailure = store.NextStamp();
        Assert.AreEqual(failedAt.ToUnixTimeMilliseconds(), afterFailure.WallMilliseconds);
        Assert.AreEqual(0u, afterFailure.Counter);

        // Expected null requires absent/deleted.
        var expectAbsent = new Change { Put = { Entry(RecordKinds.Host, "new", """{"name":"new"}""") } };
        expectAbsent.Expected[new RecordKey(RecordKinds.Host, "new")] = null;
        Assert.AreEqual(1, store.Commit(expectAbsent));
        var expectAbsentAgain = new Change { Put = { Entry(RecordKinds.Host, "new", """{"name":"again"}""") } };
        expectAbsentAgain.Expected[new RecordKey(RecordKinds.Host, "new")] = null;
        Assert.ThrowsExactly<ConfigConflictException>(() => store.Commit(expectAbsentAgain));
    }

    [TestMethod]
    public void ExpectedKinds_guards_complete_collection()
    {
        using var store = Open();
        store.Commit(new Change { Put = { Entry(RecordKinds.Snippet, "a", """{"cmd":"ls"}""") } });
        var ok = new Change { Put = { Entry(RecordKinds.Snippet, "b", """{"cmd":"pwd"}""") } };
        ok.ExpectedKinds[RecordKinds.Snippet] = [Entry(RecordKinds.Snippet, "a", """{"cmd":"ls"}""")];
        Assert.AreEqual(1, store.Commit(ok));

        var stale = new Change { Put = { Entry(RecordKinds.Snippet, "c", """{"cmd":"id"}""") } };
        stale.ExpectedKinds[RecordKinds.Snippet] = [Entry(RecordKinds.Snippet, "a", """{"cmd":"ls"}""")];
        Assert.ThrowsExactly<ConfigConflictException>(() => store.Commit(stale));
    }

    [TestMethod]
    public void Patch_updates_only_changed_field_and_conflicts_on_stale_baseline()
    {
        using var store = Open();
        store.Commit(new Change { Put = { Entry(RecordKinds.Host, "h1", """{"name":"a","note":"keep","unknown":7}""") } });

        var patch = new Change();
        patch.Patch.Add(new PatchEntry
        {
            Kind = RecordKinds.Host, Id = "h1",
            Change = new JsonChange(B("""{"name":"a"}"""), B("""{"name":"b"}""")),
        });
        Assert.AreEqual(1, store.Commit(patch));
        var payload = Encoding.UTF8.GetString(store.GetRecord(RecordKinds.Host, "h1")!.Payload!);
        Assert.AreEqual("""{"name":"b","note":"keep","unknown":7}""", payload);

        var stale = new Change();
        stale.Patch.Add(new PatchEntry
        {
            Kind = RecordKinds.Host, Id = "h1",
            Change = new JsonChange(B("""{"note":"old"}"""), B("""{"note":"new"}""")),
        });
        Assert.ThrowsExactly<ConfigConflictException>(() => store.Commit(stale));
        Assert.AreEqual(payload, Encoding.UTF8.GetString(store.GetRecord(RecordKinds.Host, "h1")!.Payload!));
    }

    [TestMethod]
    public void Local_values_support_patch_expected_and_merge()
    {
        using var store = Open();
        store.Commit(new Change { Local = { ["window"] = B("""{"w":100,"h":50}""") } });

        var patch = new Change();
        patch.LocalPatch["window"] = new JsonChange(B("""{"w":100}"""), B("""{"w":200}"""));
        patch.ExpectedLocal["window"] = B("""{"w":100,"h":50}""");
        store.Commit(patch);
        Assert.AreEqual("""{"w":200,"h":50}""", Encoding.UTF8.GetString(store.GetLocal("window")!));

        var merge = new Change();
        merge.LocalPatch["window"] = new JsonChange(B("""{"w":200}"""), B("""{"w":300}"""));
        merge.MergeLocal["window"] = (_, next) => B(Encoding.UTF8.GetString(next).Replace("}", ",\"merged\":true}"));
        store.Commit(merge);
        Assert.AreEqual("""{"w":300,"h":50,"merged":true}""", Encoding.UTF8.GetString(store.GetLocal("window")!));

        var stale = new Change();
        stale.ExpectedLocal["window"] = B("""{"w":999}""");
        stale.Local["window"] = B("""{"w":1}""");
        Assert.ThrowsExactly<ConfigConflictException>(() => store.Commit(stale));

        store.Commit(new Change { Local = { ["window"] = [] } });
        Assert.IsNull(store.GetLocal("window"));
    }

    [TestMethod]
    public void Merge_keeps_later_stamp_and_refuses_future_or_invalid_records()
    {
        using var store = Open();
        var localStamp = store.NextStamp();
        var later = new Record
        {
            Kind = RecordKinds.Host, Id = "remote", Stamp = Stamp.Make(localStamp.WallMilliseconds + 10, 0, "00000001"),
            Payload = B("""{"v":1}"""),
        };
        var older = new Record
        {
            Kind = RecordKinds.Host, Id = "old", Stamp = Stamp.Make(localStamp.WallMilliseconds - 10, 0, "00000001"),
            Payload = B("""{"v":0}"""),
        };
        var tooFuture = new Record
        {
            Kind = RecordKinds.Host, Id = "future", Stamp = Stamp.Make(_time.Now.AddDays(8).ToUnixTimeMilliseconds(), 0, "00000001"),
            Payload = B("""{"v":9}"""),
        };
        var invalid = new Record
        {
            Kind = RecordKinds.Host, Id = "bad", Stamp = later.Stamp,
            Payload = B("not json"),
        };
        var result = store.Merge(new[] { later, older, tooFuture, invalid });
        Assert.HasCount(2, result.Applied);
        Assert.AreEqual(2, result.Refused);
        Assert.AreEqual("""{"v":1}""", Encoding.UTF8.GetString(store.GetRecord(RecordKinds.Host, "remote")!.Payload!));
        Assert.IsNull(store.GetRecord(RecordKinds.Host, "future"));
        Assert.IsNull(store.GetRecord(RecordKinds.Host, "bad"));

        // Older record with same id does not replace newer one.
        var staleSame = new Record
        {
            Kind = RecordKinds.Host, Id = "remote", Stamp = Stamp.Make(localStamp.WallMilliseconds + 5, 0, "00000002"),
            Payload = B("""{"v":"stale"}"""),
        };
        var second = store.Merge(new[] { staleSame });
        Assert.IsEmpty(second.Applied);
        Assert.AreEqual("""{"v":1}""", Encoding.UTF8.GetString(store.GetRecord(RecordKinds.Host, "remote")!.Payload!));

        // Received tombstone with later stamp wins.
        var tomb = new Record
        {
            Kind = RecordKinds.Host, Id = "remote", Stamp = Stamp.Make(localStamp.WallMilliseconds + 20, 0, "00000003"),
            Deleted = true,
        };
        Assert.HasCount(1, store.Merge(new[] { tomb }).Applied);
        Assert.IsTrue(store.GetRecord(RecordKinds.Host, "remote")!.Deleted);
        Assert.HasCount(1, store.Load().Records);
        Assert.AreEqual("old", store.Load().Records[0].Id);

        // After observing a remote stamp, local writes are later than it.
        var next = store.NextStamp();
        Assert.IsTrue(next > tomb.Stamp);
    }

    [TestMethod]
    public void Prune_removes_only_old_tombstones()
    {
        using var store = Open();
        store.Commit(new Change { Put = { Entry(RecordKinds.Host, "missing", """{"v":0}""") } });
        store.Commit(new Change { Delete = { new RecordKey(RecordKinds.Host, "missing") } });
        store.Commit(new Change { Put = { Entry(RecordKinds.Host, "live", """{"v":1}""") } });
        store.Commit(new Change { Delete = { new RecordKey(RecordKinds.Host, "live") } });
        _time.Now = _time.Now.AddDays(91);
        // A live record added now keeps the test honest about live rows staying.
        store.Commit(new Change { Put = { Entry(RecordKinds.Host, "live2", """{"v":2}""") } });
        var pruned = store.Prune(TimeSpan.FromDays(90));
        Assert.AreEqual(2, pruned);
        Assert.HasCount(1, store.Records());
        Assert.AreEqual("live2", store.Records()[0].Id);
    }

    [TestMethod]
    public void Restore_keeps_before_restore_copy_and_applies_replacement()
    {
        using var store = Open();
        store.Commit(new Change { Put = { Entry(RecordKinds.Host, "old", """{"v":1}""") } });
        store.Restore(new Change { Put = { Entry(RecordKinds.Host, "new", """{"v":2}""") }, Delete = { new RecordKey(RecordKinds.Host, "old") } });
        Assert.IsTrue(File.Exists(_path + ".before-restore"));
        var ids = store.Load().Records.Select(r => r.Id).ToArray();
        CollectionAssert.AreEqual(new[] { "new" }, ids);
    }

    [TestMethod]
    public void Snapshot_returns_a_consistent_sqlite_image()
    {
        using var store = Open();
        store.Commit(new Change { Put = { Entry(RecordKinds.Setting, "a", """{"v":1}""") } });
        var snapshot = store.Snapshot();
        var copyPath = Path.Combine(_dir, "copy.db");
        File.WriteAllBytes(copyPath, snapshot);
        using var copy = ConfigStore.Open(copyPath);
        Assert.HasCount(1, copy.Load().Records);
        Assert.AreEqual(8, copy.Device.Length);
    }

    [TestMethod]
    public void Too_new_schema_and_format_are_rejected()
    {
        using (var store = Open()) { store.Commit(new Change { Put = { Entry(RecordKinds.Setting, "a", """{"v":1}""") } }); }
        Assert.ThrowsExactly<ConfigTooNewException>(() => ConfigStore.Open(_path, format: 0, time: _time));
    }

    [TestMethod]
    public void OpenShared_returns_same_instance_and_closes_with_last_holder()
    {
        var a = ConfigStore.OpenShared(_path, 1, _time);
        var b = ConfigStore.OpenShared(_path, 1, _time);
        Assert.AreSame(a, b);
        a.Dispose();
        b.Commit(new Change { Put = { Entry(RecordKinds.Setting, "x", """{"v":1}""") } });
        b.Dispose();
        Assert.ThrowsExactly<ObjectDisposedException>(() => b.Load());
        using var c = ConfigStore.OpenShared(_path, 1, _time);
        Assert.HasCount(1, c.Load().Records);
    }

    [TestMethod]
    public void Limits_reject_invalid_names_payloads_and_sizes()
    {
        using var store = Open();
        Assert.ThrowsExactly<ConfigStoreException>(() =>
            store.Commit(new Change { Put = { Entry("", "id", "{}") } }));
        Assert.ThrowsExactly<ConfigStoreException>(() =>
            store.Commit(new Change { Put = { Entry(RecordKinds.Setting, "id", "not json") } }));
        var big = Encoding.UTF8.GetBytes("{\"x\":\"" + new string('a', ConfigLimits.MaxPayload) + "\"}");
        Assert.ThrowsExactly<ConfigStoreException>(() =>
            store.Commit(new Change { Put = { new RecordEntry { Kind = RecordKinds.Setting, Id = "big", Payload = big } } }));
    }
}
