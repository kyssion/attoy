using System.Text.Json;
using Attoy.App.Services;
using Attoy.Core.Json;
using Attoy.Core.Records;
using Attoy.Infrastructure.Storage;
using Attoy.Sync;

namespace Attoy.Tests.App;

[TestClass]
public sealed class S34FileBookmarkSyncTests
{
    private string _dir = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-bookmark-sync-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public void File_bookmarks_are_synced_records_and_legacy_local_data_migrates_once()
    {
        var path = Path.Combine(_dir, "legacy.db");
        using (var store = ConfigStore.Open(path))
        {
            var legacy = new List<FileBookmark>
            {
                new() { Id = "bookmark_legacy", Name = "旧本地", LocalPath = "/tmp/legacy" },
                new() { Name = "旧远程", RemotePath = "/var/log", HostId = "host_1" },
            };
            var change = new Change { Writer = "legacy-test" };
            change.Local[FileBookmarkStore.LocalKey] = JsonSerializer.SerializeToUtf8Bytes(legacy, AttoyJson.Options);
            store.Commit(change);

            var bookmarks = new FileBookmarkStore(store);
            var list = bookmarks.List();
            Assert.HasCount(2, list);
            Assert.IsTrue(list.Any(item => item.Id == "bookmark_legacy" && item.Name == "旧本地"));
            Assert.IsTrue(list.Any(item => item.Name == "旧远程" && item.HostId == "host_1"));
            Assert.IsTrue(list.All(item => !string.IsNullOrWhiteSpace(item.Id)));
            Assert.IsTrue(store.GetRecord(RecordKinds.FileBookmark, "bookmark_legacy") is { Deleted: false });
            var local = store.GetLocal(FileBookmarkStore.LocalKey);
            Assert.IsTrue(local is null || local.Length == 0);

            var added = bookmarks.Add(new FileBookmark { Name = "新书签", LocalPath = "/tmp/new" });
            Assert.HasCount(3, new FileBookmarkStore(store).List());
            Assert.IsTrue(bookmarks.Remove(added.Id));
            Assert.HasCount(2, new FileBookmarkStore(store).List());
            Assert.IsTrue(store.GetRecord(RecordKinds.FileBookmark, added.Id) is { Deleted: true });
        }
        using (var reopened = ConfigStore.Open(path))
        {
            Assert.HasCount(2, new FileBookmarkStore(reopened).List());
        }
    }

    [TestMethod]
    public async Task File_bookmarks_sync_backup_and_respect_scope_filters()
    {
        Assert.AreEqual(SyncScope.FileBookmarks, SyncScopeMapper.ScopeForKind(RecordKinds.FileBookmark));
        Assert.IsTrue(SyncScopeMapper.IsIncluded(RecordKinds.FileBookmark, SyncScope.All));
        Assert.IsFalse(SyncScopeMapper.IsIncluded(RecordKinds.FileBookmark, SyncScope.Hosts));

        using var source = ConfigStore.Open(Path.Combine(_dir, "source.db"));
        using var target = ConfigStore.Open(Path.Combine(_dir, "target.db"));
        using var filtered = ConfigStore.Open(Path.Combine(_dir, "filtered.db"));
        using var restored = ConfigStore.Open(Path.Combine(_dir, "restored.db"));
        var sourceBookmarks = new FileBookmarkStore(source);
        var added = sourceBookmarks.Add(new FileBookmark
        {
            Name = "共享书签",
            LocalPath = "/tmp/local",
            RemotePath = "logs",
            HostId = "host_1",
        });
        var backend = new MemoryBackend();
        var options = new SyncOptions { Scopes = SyncScope.FileBookmarks, Kdf = BackupKdfOptions.TestFast };
        Assert.IsTrue((await new SyncService(source, backend, "pw", options).SyncAsync()).Success);
        Assert.IsTrue((await new SyncService(target, backend, "pw", options).SyncAsync()).Success);
        var synced = new FileBookmarkStore(target).List();
        Assert.HasCount(1, synced);
        Assert.AreEqual(added.Id, synced[0].Id);
        Assert.AreEqual("共享书签", synced[0].Name);
        Assert.AreEqual("/tmp/local", synced[0].LocalPath);
        Assert.AreEqual("logs", synced[0].RemotePath);
        Assert.AreEqual("host_1", synced[0].HostId);

        var settingsOnly = new SyncOptions { Scopes = SyncScope.Settings, Kdf = BackupKdfOptions.TestFast };
        Assert.IsTrue((await new SyncService(filtered, backend, "pw", settingsOnly).SyncAsync()).Success);
        Assert.IsEmpty(new FileBookmarkStore(filtered).List());

        var backup = BackupService.Export(source, "pw", new BackupOptions { Kdf = BackupKdfOptions.TestFast });
        var archive = BackupService.Read(backup, "pw");
        Assert.IsTrue(archive.Preview.Kinds.ContainsKey(RecordKinds.FileBookmark));
        BackupService.Import(restored, backup, "pw");
        Assert.HasCount(1, new FileBookmarkStore(restored).List());

        Assert.IsTrue(sourceBookmarks.Remove(added.Id));
        Assert.IsTrue((await new SyncService(source, backend, "pw", options).SyncAsync()).Success);
        Assert.IsTrue((await new SyncService(target, backend, "pw", options).SyncAsync()).Success);
        Assert.IsEmpty(new FileBookmarkStore(target).List());
        Assert.IsTrue(target.GetRecord(RecordKinds.FileBookmark, added.Id) is { Deleted: true });
    }

    private sealed class MemoryBackend : ISyncBackend
    {
        private byte[]? _payload;
        private int _version;
        public string Id => "memory-bookmark";

        public Task<SyncRemoteState?> FetchAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(_payload is null ? null : new SyncRemoteState(_version.ToString(), _payload));

        public Task<SyncPushResult> PushAsync(SyncRemoteState? expected, byte[] encryptedPayload, CancellationToken cancellationToken = default)
        {
            if (expected?.ETag is { } etag && etag != _version.ToString())
                return Task.FromResult(SyncPushResult.ConflictResult());
            _payload = encryptedPayload;
            _version++;
            return Task.FromResult(SyncPushResult.Ok(_version.ToString()));
        }
    }
}
