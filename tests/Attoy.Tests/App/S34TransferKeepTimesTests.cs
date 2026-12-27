using Attoy.App.Services;
using Attoy.App.ViewModels;

namespace Attoy.Tests.App;

[TestClass]
public sealed class S34TransferKeepTimesTests
{
    private static readonly DateTimeOffset SourceTime = new(2021, 2, 3, 4, 5, 6, TimeSpan.Zero);
    private string _dir = null!;
    private LocalFileBackend _local = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-keep-times-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _local = new LocalFileBackend();
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public async Task Transfer_queue_preserves_file_and_folder_modification_times()
    {
        var source = Path.Combine(_dir, "source.txt");
        await File.WriteAllTextAsync(source, "timestamp-payload");
        File.SetLastWriteTimeUtc(source, SourceTime.UtcDateTime);
        var target = Path.Combine(_dir, "out", "source.txt");
        var queue = new TransferQueueViewModel { Parallelism = 1 };
        Assert.IsTrue(queue.PreserveTimes);
        var upload = queue.Enqueue(TransferDirection.Upload, _local, _local, source, target, new FileInfo(source).Length);
        await queue.WaitForIdleAsync();
        Assert.AreEqual(TransferState.Completed, upload.State, upload.ErrorMessage);
        Assert.AreEqual("完成", upload.StatusDetail);
        AssertWriteTime(target, SourceTime);

        var downloadSource = Path.Combine(_dir, "download-source.txt");
        await File.WriteAllTextAsync(downloadSource, "download-time");
        var downloadTime = new DateTimeOffset(2020, 6, 7, 8, 9, 10, TimeSpan.Zero);
        File.SetLastWriteTimeUtc(downloadSource, downloadTime.UtcDateTime);
        var downloadTarget = Path.Combine(_dir, "download-target.txt");
        var download = queue.Enqueue(TransferDirection.Download, _local, _local, downloadSource, downloadTarget, new FileInfo(downloadSource).Length);
        await queue.WaitForIdleAsync();
        Assert.AreEqual(TransferState.Completed, download.State, download.ErrorMessage);
        AssertWriteTime(downloadTarget, downloadTime);

        var folder = Path.Combine(_dir, "folder");
        var nested = Path.Combine(folder, "nested");
        Directory.CreateDirectory(nested);
        var fileA = Path.Combine(folder, "a.txt");
        var fileB = Path.Combine(nested, "b.txt");
        await File.WriteAllTextAsync(fileA, "a");
        await File.WriteAllTextAsync(fileB, "b");
        var timeA = new DateTimeOffset(2019, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var timeB = new DateTimeOffset(2018, 7, 8, 9, 10, 11, TimeSpan.Zero);
        File.SetLastWriteTimeUtc(fileA, timeA.UtcDateTime);
        File.SetLastWriteTimeUtc(fileB, timeB.UtcDateTime);
        var scan = await FolderTransferScanner.ScanAsync(_local,
            new FileEntry("folder", folder, 0, FileEntryKind.Directory, "rwxr-xr-x", null));
        var folderTarget = Path.Combine(_dir, "folder-out");
        var folderItem = queue.EnqueueFolder(TransferDirection.Upload, _local, _local, scan, folderTarget);
        await queue.WaitForIdleAsync();
        Assert.AreEqual(TransferState.Completed, folderItem.State, folderItem.ErrorMessage);
        Assert.AreEqual("完成", folderItem.StatusDetail);
        AssertWriteTime(Path.Combine(folderTarget, "a.txt"), timeA);
        AssertWriteTime(Path.Combine(folderTarget, "nested", "b.txt"), timeB);
    }

    [TestMethod]
    public async Task Transfer_queue_skips_times_when_disabled_and_warns_when_target_rejects()
    {
        var source = Path.Combine(_dir, "old.txt");
        await File.WriteAllTextAsync(source, "old-time");
        File.SetLastWriteTimeUtc(source, new DateTimeOffset(2001, 1, 1, 0, 0, 0, TimeSpan.Zero).UtcDateTime);
        var disabledTarget = Path.Combine(_dir, "disabled.txt");
        var disabledQueue = new TransferQueueViewModel { PreserveTimes = false, Parallelism = 1 };
        var disabledItem = disabledQueue.Enqueue(TransferDirection.Upload, _local, _local, source, disabledTarget, new FileInfo(source).Length);
        await disabledQueue.WaitForIdleAsync();
        Assert.AreEqual(TransferState.Completed, disabledItem.State, disabledItem.ErrorMessage);
        Assert.AreEqual("完成", disabledItem.StatusDetail);
        var disabledTime = new DateTimeOffset(File.GetLastWriteTimeUtc(disabledTarget), TimeSpan.Zero);
        Assert.IsLessThan(5, Math.Abs((disabledTime - DateTimeOffset.UtcNow).TotalMinutes));


        var rejectingQueue = new TransferQueueViewModel { Parallelism = 1 };
        var rejectingTarget = new RejectTimeBackend();
        var rejectingPath = Path.Combine(_dir, "rejecting.txt");
        var rejectingItem = rejectingQueue.Enqueue(TransferDirection.Upload, _local, rejectingTarget, source, rejectingPath, new FileInfo(source).Length);
        await rejectingQueue.WaitForIdleAsync();
        Assert.AreEqual(TransferState.Completed, rejectingItem.State, rejectingItem.ErrorMessage);
        StringAssert.Contains(rejectingItem.StatusDetail, "修改时间未保留");
        Assert.IsTrue(File.Exists(rejectingPath));

        var panel = new FilePanelViewModel(_dir);
        Assert.IsTrue(panel.PreserveTimes);
        Assert.IsTrue(panel.TransferQueue.PreserveTimes);
        panel.PreserveTimes = false;
        Assert.IsFalse(panel.TransferQueue.PreserveTimes);
        panel.PreserveTimes = true;
        Assert.IsTrue(panel.TransferQueue.PreserveTimes);
        var clone = panel.CloneForTab(panel.TransferQueue);
        Assert.IsTrue(clone.PreserveTimes);
        panel.PreserveTimes = false;
        var cloneOff = panel.CloneForTab(panel.TransferQueue);
        Assert.IsFalse(cloneOff.PreserveTimes);
        Assert.IsFalse(cloneOff.TransferQueue.PreserveTimes);
        Assert.IsNull(await _local.GetLastWriteTimeAsync(Path.Combine(_dir, "missing.txt")));
        await Assert.ThrowsExactlyAsync<FileNotFoundException>(() =>
            _local.SetLastWriteTimeAsync(Path.Combine(_dir, "missing.txt"), SourceTime));
    }

    private static void AssertWriteTime(string path, DateTimeOffset expected)
    {
        var actual = new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero);
        Assert.IsLessThan(2, Math.Abs((actual - expected).TotalSeconds), $"expected {expected:O}, got {actual:O}");
    }

    private sealed class RejectTimeBackend : IFileBackend
    {
        private readonly LocalFileBackend _inner = new();
        public bool IsRemote => false;
        public string Normalize(string path) => _inner.Normalize(path);
        public string Combine(string directory, string name) => _inner.Combine(directory, name);
        public string Parent(string path) => _inner.Parent(path);
        public Task<IReadOnlyList<FileEntry>> ListAsync(string path, CancellationToken cancellationToken = default) => _inner.ListAsync(path, cancellationToken);
        public Task<bool> ExistsAsync(string path, CancellationToken cancellationToken = default) => _inner.ExistsAsync(path, cancellationToken);
        public Task CreateDirectoryAsync(string path, CancellationToken cancellationToken = default) => _inner.CreateDirectoryAsync(path, cancellationToken);
        public Task RenameAsync(string path, string newName, bool overwrite = false, CancellationToken cancellationToken = default) =>
            _inner.RenameAsync(path, newName, overwrite, cancellationToken);
        public Task DeleteAsync(FileEntry entry, CancellationToken cancellationToken = default) => _inner.DeleteAsync(entry, cancellationToken);
        public Task UploadAsync(string localPath, string remotePath, Action<long>? progress, CancellationToken cancellationToken = default) =>
            _inner.UploadAsync(localPath, remotePath, progress, cancellationToken);
        public Task DownloadAsync(string remotePath, string localPath, Action<long>? progress, CancellationToken cancellationToken = default) =>
            _inner.DownloadAsync(remotePath, localPath, progress, cancellationToken);
        public Task<DateTimeOffset?> GetLastWriteTimeAsync(string path, CancellationToken cancellationToken = default) =>
            _inner.GetLastWriteTimeAsync(path, cancellationToken);
        public Task SetLastWriteTimeAsync(string path, DateTimeOffset modifiedUtc, CancellationToken cancellationToken = default) =>
            throw new IOException("timestamp rejected");
    }
}
