using Attoy.App.Services;
using Attoy.App.ViewModels;

namespace Attoy.Tests.App;

[TestClass]
public sealed class S34TransferCenterTests
{
    private sealed class ProgressBackend : IFileBackend
    {
        private readonly LocalFileBackend _inner = new();
        public bool IsRemote => true;
        public string Normalize(string path) => _inner.Normalize(path);
        public string Combine(string directory, string name) => _inner.Combine(directory, name);
        public string Parent(string path) => _inner.Parent(path);
        public Task<IReadOnlyList<FileEntry>> ListAsync(string path, CancellationToken cancellationToken = default) => _inner.ListAsync(path, cancellationToken);
        public Task<bool> ExistsAsync(string path, CancellationToken cancellationToken = default) => _inner.ExistsAsync(path, cancellationToken);
        public Task CreateDirectoryAsync(string path, CancellationToken cancellationToken = default) => _inner.CreateDirectoryAsync(path, cancellationToken);
        public Task RenameAsync(string path, string newName, bool overwrite = false, CancellationToken cancellationToken = default) => _inner.RenameAsync(path, newName, overwrite, cancellationToken);
        public Task DeleteAsync(FileEntry entry, CancellationToken cancellationToken = default) => _inner.DeleteAsync(entry, cancellationToken);
        public Task UploadAsync(string localPath, string remotePath, Action<long>? progress, CancellationToken cancellationToken = default) =>
            _inner.UploadAsync(localPath, remotePath, progress, cancellationToken);
        public Task DownloadAsync(string remotePath, string localPath, Action<long>? progress, CancellationToken cancellationToken = default) =>
            _inner.DownloadAsync(remotePath, localPath, progress, cancellationToken);
        public async Task DownloadResumableAsync(string remotePath, string localPath, string partialPath, Action<long>? progress, CancellationToken cancellationToken = default)
        {
            await Task.Delay(150, cancellationToken);
            progress?.Invoke(200);
            await Task.Delay(250, cancellationToken);
            progress?.Invoke(700);
            await Task.Delay(250, cancellationToken);
            progress?.Invoke(1200);
            await Task.Delay(150, cancellationToken);
            await _inner.DownloadResumableAsync(remotePath, localPath, partialPath, null, cancellationToken);
        }
    }

    private static string CreateTempDirectory(string prefix)
    {
        var dir = Path.Combine(Path.GetTempPath(), prefix + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [TestMethod]
    public async Task Transfer_queue_tracks_speed_eta_and_history_timestamps()
    {
        var temp = CreateTempDirectory("attoy-transfer-speed");
        try
        {
            var source = Path.Combine(temp, "source.bin");
            await File.WriteAllBytesAsync(source, new byte[1400]);
            var target = Path.Combine(temp, "target.bin");
            var queue = new TransferQueueViewModel();
            var item = queue.Enqueue(TransferDirection.Download, new ProgressBackend(), new LocalFileBackend(), source, target, 1400);
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (item.State != TransferState.Completed && (item.BytesPerSecond <= 0 || item.EtaSeconds <= 0) && DateTime.UtcNow < deadline)
                await Task.Delay(20);
            Assert.IsGreaterThan(0, item.BytesPerSecond);
            Assert.IsGreaterThan(0, item.EtaSeconds);
            StringAssert.Contains(item.SpeedText, "速度");
            StringAssert.Contains(item.EtaText, "剩余");
            Assert.IsNotNull(item.StartedAt);
            Assert.IsNull(item.FinishedAt);

            await queue.WaitForIdleAsync();
            Assert.AreEqual(TransferState.Completed, item.State);
            Assert.IsNotNull(item.StartedAt);
            Assert.IsNotNull(item.FinishedAt);
            Assert.AreEqual("100%", item.ProgressText);
            StringAssert.Contains(item.SizeText, "KiB");
            Assert.IsEmpty(item.SpeedText);
            Assert.IsEmpty(item.EtaText);
            Assert.IsTrue(File.Exists(target));
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch (IOException) { }
        }
    }

    [TestMethod]
    public async Task Transfer_center_filters_retries_failed_and_clears_finished()
    {
        var temp = CreateTempDirectory("attoy-transfer-center");
        try
        {
            var local = new LocalFileBackend();
            var queue = new TransferQueueViewModel();
            var source = Path.Combine(temp, "ok.txt");
            File.WriteAllText(source, "ok");
            var okTarget = Path.Combine(temp, "out", "ok.txt");
            _ = queue.Enqueue(TransferDirection.Upload, local, local, source, okTarget, 2);
            await queue.WaitForIdleAsync();
            var missing = Path.Combine(temp, "missing.txt");
            var failedTarget = Path.Combine(temp, "out", "missing.txt");
            _ = queue.Enqueue(TransferDirection.Upload, local, local, missing, failedTarget, 10);
            await queue.WaitForIdleAsync();
            Assert.AreEqual(1, queue.Items.Count(item => item.State == TransferState.Completed));
            Assert.AreEqual(1, queue.Items.Count(item => item.State == TransferState.Failed));

            using var center = new TransferCenterViewModel(queue);
            Assert.HasCount(2, center.VisibleItems);
            StringAssert.Contains(center.Summary, "共 2 项");
            Assert.IsTrue(center.HasFailed);
            center.SelectedFilter = center.Filters.Single(option => option.Value == "failed");
            Assert.HasCount(1, center.VisibleItems);
            Assert.AreEqual(TransferState.Failed, center.VisibleItems[0].State);
            center.SelectedFilter = center.Filters.Single(option => option.Value == "finished");
            Assert.HasCount(1, center.VisibleItems);
            Assert.AreEqual(TransferState.Completed, center.VisibleItems[0].State);
            center.SelectedFilter = center.Filters[0];

            File.WriteAllText(missing, "now-present");
            center.RetryFailedCommand.Execute(null);
            StringAssert.Contains(center.StatusMessage, "已重试 1");
            await queue.WaitForIdleAsync();
            Assert.AreEqual(0, center.FailedCount);
            Assert.IsFalse(center.HasFailed);
            Assert.AreEqual(2, center.FinishedCount);

            center.ClearFinishedCommand.Execute(null);
            Assert.IsEmpty(queue.Items);
            Assert.IsEmpty(center.VisibleItems);
            StringAssert.Contains(center.StatusMessage, "已清理 2");
            StringAssert.Contains(center.EmptyText, "暂无传输任务");

            var workspace = new TerminalWorkspaceViewModel();
            var requests = 0;
            workspace.OpenTransferCenterRequested += () => requests++;
            workspace.OpenTransferCenterCommand.Execute(null);
            Assert.AreEqual(1, requests);
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch (IOException) { }
        }
    }
}
