using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.Infrastructure.Storage;

namespace Attoy.Tests.App;

[TestClass]
public sealed class S34TransferHistoryTests
{
    private string _dir = null!;
    private LocalFileBackend _local = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-transfer-history-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _local = new LocalFileBackend();
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private string Write(string relative, string content = "payload")
    {
        var path = Path.Combine(_dir, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    [TestMethod]
    public void History_store_persists_limits_removes_clears_and_notifies()
    {
        var baseTime = new DateTimeOffset(2026, 12, 27, 1, 0, 0, TimeSpan.Zero);
        var configDir = Path.Combine(_dir, "config");
        Directory.CreateDirectory(configDir);
        using (var store = ConfigStore.Open(Path.Combine(configDir, "config.db")))
        {
            var history = new TransferHistoryStore(store);
            var changes = 0;
            history.Changed += () => changes++;
            history.Add(new TransferHistoryEntry
            {
                Name = "first.txt",
                Timestamp = baseTime,
                Direction = TransferDirection.Upload,
                SourcePath = "/local/first.txt",
                TargetPath = "/remote/first.txt",
                TotalBytes = 12,
                State = TransferState.Completed,
            });
            history.Add(new TransferHistoryEntry
            {
                Name = "second.txt",
                Timestamp = baseTime.AddSeconds(5),
                Direction = TransferDirection.Download,
                SourcePath = "/remote/second.txt",
                TargetPath = "/local/second.txt",
                TotalBytes = 2048,
                State = TransferState.Failed,
                ErrorMessage = "disk full",
            });
            Assert.AreEqual(2, changes);
            var list = history.List();
            Assert.HasCount(2, list);
            Assert.AreEqual("second.txt", list[0].Name);
            Assert.AreEqual("first.txt", list[1].Name);
            StringAssert.StartsWith(list[0].Id, "transfer_");
            Assert.AreEqual("下载", list[0].DirectionText);
            Assert.AreEqual("失败", list[0].StateText);
            Assert.IsTrue(list[0].IsFailed);
            Assert.IsTrue(list[0].HasError);
            Assert.AreEqual("2 KiB", list[0].SizeText);
            Assert.AreEqual("/local/second.txt", list[0].PathText);

            var reloaded = new TransferHistoryStore(store);
            Assert.HasCount(2, reloaded.List());
            Assert.AreEqual("second.txt", reloaded.List()[0].Name);

            Assert.IsTrue(history.Remove(list[0].Id));
            Assert.IsFalse(history.Remove("missing"));
            Assert.HasCount(1, history.List());
            history.Clear();
            Assert.IsEmpty(history.List());
            Assert.AreEqual(4, changes); // 2 add + 1 remove + 1 clear; failed remove does not notify
        }
        using (var store = ConfigStore.Open(Path.Combine(configDir, "config.db")))
        {
            Assert.IsEmpty(new TransferHistoryStore(store).List());
        }

        var memory = new TransferHistoryStore();
        for (var i = 0; i < TransferHistoryStore.MaxEntries + 8; i++)
        {
            memory.Add(new TransferHistoryEntry
            {
                Name = $"file-{i}.txt",
                Timestamp = baseTime.AddSeconds(i),
                Direction = TransferDirection.Upload,
                SourcePath = "/a",
                TargetPath = "/b",
                State = TransferState.Completed,
            });
        }
        var capped = memory.List();
        Assert.HasCount(TransferHistoryStore.MaxEntries, capped);
        Assert.AreEqual($"file-{TransferHistoryStore.MaxEntries + 7}.txt", capped[0].Name);
        Assert.AreEqual($"file-8.txt", capped[^1].Name);
    }

    [TestMethod]
    public async Task Queue_records_history_and_center_lists_removes_clears_and_locates()
    {
        var history = new TransferHistoryStore();
        var queue = new TransferQueueViewModel(history);
        var source = Write("source.txt", "history-payload");
        var target = Path.Combine(_dir, "out", "source.txt");
        queue.Enqueue(TransferDirection.Upload, _local, _local, source, target, new FileInfo(source).Length);
        var upload = queue.Items[^1];
        await queue.WaitForIdleAsync();
        Assert.AreEqual(TransferState.Completed, upload.State, upload.ErrorMessage);
        Assert.HasCount(1, history.List());
        var completed = history.List()[0];
        Assert.AreEqual("source.txt", completed.Name);
        Assert.AreEqual(TransferDirection.Upload, completed.Direction);
        Assert.AreEqual(TransferState.Completed, completed.State);
        Assert.AreEqual(target, completed.TargetPath);

        var missing = Path.Combine(_dir, "missing.txt");
        queue.Enqueue(TransferDirection.Upload, _local, _local, missing, Path.Combine(_dir, "out", "missing.txt"), 10);
        await queue.WaitForIdleAsync();
        Assert.HasCount(2, history.List());
        var failed = history.List()[0];
        Assert.AreEqual(TransferState.Failed, failed.State);
        Assert.IsTrue(failed.IsFailed);
        StringAssert.Contains(failed.ErrorMessage, "missing.txt");

        queue.ConflictPolicy = TransferConflictPolicy.Skip;
        queue.Enqueue(TransferDirection.Upload, _local, _local, source, target, 15);
        await queue.WaitForIdleAsync();
        Assert.HasCount(3, history.List());
        Assert.AreEqual(TransferState.Skipped, history.List()[0].State);

        using (var center = new TransferCenterViewModel(queue))
        {
            Assert.AreEqual(3, center.HistoryCount);
            Assert.IsTrue(center.HasHistory);
            StringAssert.Contains(center.HistorySummary, "3 条");
            TransferHistoryEntry? located = null;
            center.LocateRequested += entry => located = entry;
            center.LocateHistory(failed);
            Assert.AreSame(failed, located);
            center.RemoveHistory(center.HistoryItems.First(entry => entry.State == TransferState.Failed));
            Assert.AreEqual(2, center.HistoryCount);
            StringAssert.Contains(center.StatusMessage, "已移除历史记录");
            center.ClearHistoryCommand.Execute(null);
            Assert.AreEqual(0, center.HistoryCount);
            Assert.IsFalse(center.HasHistory);
            StringAssert.Contains(center.StatusMessage, "已清空 2 条");
            Assert.IsEmpty(history.List());

            // Live updates from the shared queue history store keep the open center in sync.
            var downloadTarget = Path.Combine(_dir, "download", "source.txt");
            queue.ConflictPolicy = TransferConflictPolicy.Replace;
            queue.Enqueue(TransferDirection.Download, _local, _local, target, downloadTarget, 15);
            await queue.WaitForIdleAsync();
            Assert.AreEqual(1, center.HistoryCount);
            Assert.AreEqual(TransferDirection.Download, center.HistoryItems[0].Direction);
        }

        // Folder transfers record file counts and folder flags in history.
        var folder = Path.Combine(_dir, "folder");
        Write(Path.Combine("folder", "a.txt"), "a");
        Write(Path.Combine("folder", "sub", "b.txt"), "b");
        var scan = await FolderTransferScanner.ScanAsync(_local, new FileEntry("folder", folder, 0, FileEntryKind.Directory, "rwx", null));
        queue.ConflictPolicy = TransferConflictPolicy.KeepBoth;
        var folderTarget = Path.Combine(_dir, "folder-copy");
        queue.EnqueueFolder(TransferDirection.Download, _local, _local, scan, folderTarget);
        await queue.WaitForIdleAsync();
        var folderHistory = history.List()[0];
        Assert.IsTrue(folderHistory.IsFolder);
        Assert.AreEqual(2, folderHistory.FileCount);
        Assert.AreEqual(2, folderHistory.CompletedFiles);
        Assert.AreEqual("2/2 文件", folderHistory.FileCountText);
    }

    [TestMethod]
    public async Task File_panel_locates_transfer_history_local_and_remote_paths()
    {
        var report = Write(Path.Combine("sub", "report.txt"), "report");
        var panel = new FilePanelViewModel(_dir);
        await panel.InitializeAsync();
        var downloadEntry = new TransferHistoryEntry
        {
            Name = "report.txt",
            Direction = TransferDirection.Download,
            SourcePath = "/remote/report.txt",
            TargetPath = report,
            State = TransferState.Failed,
        };
        Assert.IsTrue(await panel.LocateTransferHistoryAsync(downloadEntry));
        Assert.IsTrue(panel.IsOpen);
        Assert.IsTrue(panel.ShowLocal);
        Assert.AreEqual(Path.Combine(_dir, "sub"), panel.LocalBrowser.CurrentPath);
        Assert.AreEqual("report.txt", panel.LocalBrowser.SelectedEntry?.Name);
        StringAssert.Contains(panel.StatusMessage, "已定位本地路径");

        await panel.LocalBrowser.NavigateAsync(_dir);
        var uploadEntry = new TransferHistoryEntry
        {
            Name = "report.txt",
            Direction = TransferDirection.Upload,
            SourcePath = report,
            TargetPath = "remote/report.txt",
            State = TransferState.Failed,
        };
        Assert.IsTrue(await panel.LocateTransferHistoryAsync(uploadEntry));
        Assert.AreEqual(Path.Combine(_dir, "sub"), panel.LocalBrowser.CurrentPath);
        Assert.AreEqual("report.txt", panel.LocalBrowser.SelectedEntry?.Name);

        var missingEntry = new TransferHistoryEntry
        {
            Name = "new.txt",
            Direction = TransferDirection.Download,
            SourcePath = "/remote/new.txt",
            TargetPath = Path.Combine(_dir, "missing", "deep", "new.txt"),
            State = TransferState.Failed,
        };
        Assert.IsTrue(await panel.LocateTransferHistoryAsync(missingEntry));
        Assert.AreEqual(_dir, panel.LocalBrowser.CurrentPath);
        StringAssert.Contains(panel.StatusMessage, "已打开本地目录");

        var remoteBackend = new RemoteStubBackend(new Dictionary<string, List<FileEntry>>
        {
            ["logs"] = [new FileEntry("failed.txt", "logs/failed.txt", 5, FileEntryKind.File, "rw-", null)],
        });
        panel.RemoteBrowser = new FileBrowserViewModel(remoteBackend, ".");
        panel.HasRemote = true;
        await panel.RemoteBrowser.InitializeAsync();
        var remoteUpload = new TransferHistoryEntry
        {
            Name = "failed.txt",
            Direction = TransferDirection.Upload,
            SourcePath = report,
            TargetPath = "logs/failed.txt",
            State = TransferState.Failed,
        };
        Assert.IsTrue(await panel.LocateTransferHistoryAsync(remoteUpload));
        Assert.IsFalse(panel.ShowLocal);
        Assert.AreEqual("logs", panel.RemoteBrowser.CurrentPath);
        Assert.AreEqual("failed.txt", panel.RemoteBrowser.SelectedEntry?.Name);
        StringAssert.Contains(panel.StatusMessage, "已定位远程路径");
    }

    private sealed class RemoteStubBackend : IFileBackend
    {
        private readonly Dictionary<string, List<FileEntry>> _entries;
        public RemoteStubBackend(Dictionary<string, List<FileEntry>> entries) => _entries = entries;
        public bool IsRemote => true;
        public string Normalize(string path) => RemotePath.Normalize(path);
        public string Combine(string directory, string name) => RemotePath.Combine(directory, name);
        public string Parent(string path) => RemotePath.Parent(path);
        public Task<IReadOnlyList<FileEntry>> ListAsync(string path, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<FileEntry>>(_entries.TryGetValue(Normalize(path), out var entries) ? entries : []);
        public Task<bool> ExistsAsync(string path, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task CreateDirectoryAsync(string path, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RenameAsync(string path, string newName, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DeleteAsync(FileEntry entry, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task UploadAsync(string localPath, string remotePath, Action<long>? progress, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DownloadAsync(string remotePath, string localPath, Action<long>? progress, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
