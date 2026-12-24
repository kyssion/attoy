using Attoy.App.Services;
using Attoy.App.ViewModels;

namespace Attoy.Tests.App;

[TestClass]
public sealed class FileWorkbenchTests
{
    private string _dir = null!;
    private LocalFileBackend _local = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-files-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _local = new LocalFileBackend();
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public void Remote_path_normalizes_combines_and_walks_parents()
    {
        Assert.AreEqual(".", RemotePath.Normalize(""));
        Assert.AreEqual(".", RemotePath.Normalize("./a/.."));
        Assert.AreEqual("a/b", RemotePath.Combine(".", "a/b"));
        Assert.AreEqual("/srv/app", RemotePath.Combine("/srv/", "app/"));
        Assert.AreEqual("a/b", RemotePath.Normalize("a//b/"));
        Assert.AreEqual("/srv", RemotePath.Parent("/srv/app"));
        Assert.AreEqual(".", RemotePath.Parent("file.txt"));
        Assert.AreEqual("/", RemotePath.Parent("/srv"));
        Assert.AreEqual("report.txt", RemotePath.FileName("/home/u/report.txt"));
    }

    [TestMethod]
    public async Task Browser_navigates_filters_hides_sorts_and_edits_local_files()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "zeta-dir"));
        File.WriteAllText(Path.Combine(_dir, "b.txt"), "hello");
        File.WriteAllText(Path.Combine(_dir, ".hidden"), "secret");
        var vm = new FileBrowserViewModel(_local, _dir);
        await vm.InitializeAsync();
        Assert.IsTrue(vm.HasEntries);
        Assert.AreEqual("zeta-dir", vm.FilteredEntries[0].Name); // directory first
        Assert.IsTrue(vm.FilteredEntries.Any(entry => entry.Name == "b.txt"));
        Assert.IsFalse(vm.FilteredEntries.Any(entry => entry.Name == ".hidden"));

        vm.ShowHidden = true;
        Assert.IsTrue(vm.FilteredEntries.Any(entry => entry.Name == ".hidden"));
        vm.SearchQuery = "b.txt";
        Assert.HasCount(1, vm.FilteredEntries);
        vm.SearchQuery = "";
        vm.ShowHidden = false;

        vm.SelectedEntry = vm.FilteredEntries.First(entry => entry.Name == "zeta-dir");
        await vm.OpenSelectedCommand.ExecuteAsync(null);
        Assert.AreEqual("zeta-dir", Path.GetFileName(vm.CurrentPath));
        await vm.NavigateAsync(_dir);
        Assert.AreEqual(_dir, vm.CurrentPath);

        await vm.CreateDirectoryAsync("new-folder");
        Assert.IsTrue(Directory.Exists(Path.Combine(_dir, "new-folder")));
        vm.SelectedEntry = vm.FilteredEntries.First(entry => entry.Name == "b.txt");
        await vm.RenameSelectedAsync("renamed.txt");
        Assert.IsTrue(File.Exists(Path.Combine(_dir, "renamed.txt")));
        Assert.IsFalse(File.Exists(Path.Combine(_dir, "b.txt")));
        vm.SelectedEntry = vm.FilteredEntries.First(entry => entry.Name == "new-folder");
        await vm.DeleteSelectedAsync();
        Assert.IsFalse(Directory.Exists(Path.Combine(_dir, "new-folder")));
        StringAssert.Contains(vm.StatusMessage, "已删除");
    }

    [TestMethod]
    public async Task Queue_uploads_downloads_with_conflict_policies_and_progress()
    {
        var localDir = Path.Combine(_dir, "local");
        var remoteDir = Path.Combine(_dir, "remote");
        Directory.CreateDirectory(localDir);
        Directory.CreateDirectory(remoteDir);
        var source = Path.Combine(localDir, "report.txt");
        File.WriteAllText(source, "payload-123");
        var target = Path.Combine(remoteDir, "report.txt");

        var queue = new TransferQueueViewModel { Parallelism = 2, ConflictPolicy = TransferConflictPolicy.KeepBoth };
        queue.Enqueue(TransferDirection.Upload, _local, _local, source, target, new FileInfo(source).Length);
        await queue.WaitForIdleAsync();
        Assert.AreEqual(TransferState.Completed, queue.Items[0].State);
        Assert.AreEqual("payload-123", File.ReadAllText(target));
        Assert.AreEqual(1.0, queue.Items[0].Progress);

        queue.Enqueue(TransferDirection.Upload, _local, _local, source, target, new FileInfo(source).Length);
        await queue.WaitForIdleAsync();
        Assert.AreEqual(TransferState.Completed, queue.Items[1].State);
        Assert.AreEqual(Path.Combine(remoteDir, "report (1).txt"), queue.Items[1].TargetPath);
        Assert.IsTrue(File.Exists(queue.Items[1].TargetPath));

        queue.ConflictPolicy = TransferConflictPolicy.Skip;
        queue.Enqueue(TransferDirection.Upload, _local, _local, source, target, new FileInfo(source).Length);
        await queue.WaitForIdleAsync();
        Assert.AreEqual(TransferState.Skipped, queue.Items[2].State);

        File.WriteAllText(source, "replacement");
        queue.ConflictPolicy = TransferConflictPolicy.Replace;
        queue.Enqueue(TransferDirection.Upload, _local, _local, source, target, new FileInfo(source).Length);
        await queue.WaitForIdleAsync();
        Assert.AreEqual(TransferState.Completed, queue.Items[3].State);
        Assert.AreEqual("replacement", File.ReadAllText(target));

        var downloadDir = Path.Combine(_dir, "download");
        Directory.CreateDirectory(downloadDir);
        var downloaded = Path.Combine(downloadDir, "report.txt");
        queue.Enqueue(TransferDirection.Download, _local, _local, target, downloaded, new FileInfo(target).Length);
        await queue.WaitForIdleAsync();
        Assert.AreEqual(TransferState.Completed, queue.Items[4].State);
        Assert.AreEqual("replacement", File.ReadAllText(downloaded));
        Assert.HasCount(5, queue.Items);
        Assert.AreEqual(0, queue.ActiveCount);
        Assert.IsTrue(queue.HasItems);
    }

    [TestMethod]
    public async Task Queue_failure_can_retry_and_cancel_delayed_transfer()
    {
        var source = Path.Combine(_dir, "missing.txt");
        var target = Path.Combine(_dir, "out", "missing.txt");
        var queue = new TransferQueueViewModel();
        var failed = queue.Enqueue(TransferDirection.Upload, _local, _local, source, target, 10);
        await queue.WaitForIdleAsync();
        Assert.AreEqual(TransferState.Failed, failed.State);
        Assert.IsTrue(failed.HasError);
        File.WriteAllText(source, "now-exists");
        Assert.IsTrue(queue.Retry(failed));
        await queue.WaitForIdleAsync();
        Assert.AreEqual(TransferState.Completed, failed.State);
        Assert.AreEqual("now-exists", File.ReadAllText(target));

        var slow = new SlowBackend(Path.Combine(_dir, "slow"));
        var slowSource = Path.Combine(_dir, "slow.txt");
        File.WriteAllText(slowSource, "slow");
        var slowTarget = Path.Combine(_dir, "slow-out.txt");
        var cancelled = queue.Enqueue(TransferDirection.Download, slow, _local, slowSource, slowTarget, 4);
        queue.Cancel(cancelled);
        await queue.WaitForIdleAsync();
        Assert.AreEqual(TransferState.Cancelled, cancelled.State);
        Assert.IsFalse(File.Exists(slowTarget));
    }

    [TestMethod]
    public async Task Panel_adds_upload_and_download_jobs_for_selected_files()
    {
        var localDir = Path.Combine(_dir, "local-panel");
        var remoteDir = Path.Combine(_dir, "remote-panel");
        Directory.CreateDirectory(localDir);
        Directory.CreateDirectory(remoteDir);
        File.WriteAllText(Path.Combine(localDir, "a.txt"), "hello");
        var panel = new FilePanelViewModel(localDir);
        await panel.InitializeAsync();

        // Without a remote browser upload/download report a helpful status instead of throwing.
        await panel.UploadSelectedAsync();
        StringAssert.Contains(panel.StatusMessage, "SSH");
        await panel.DownloadSelectedAsync();
        StringAssert.Contains(panel.StatusMessage, "SSH");

        panel.LocalBrowser.SelectedEntry = panel.LocalBrowser.FilteredEntries.First();
        Assert.AreEqual("a.txt", panel.LocalBrowser.SelectedEntry.Name);
        panel.ToggleOpen();
        Assert.IsTrue(panel.IsOpen);
        panel.CloseCommand.Execute(null);
        Assert.IsFalse(panel.IsOpen);
        panel.ShowRemotePanelCommand.Execute(null);
        Assert.IsTrue(panel.IsRemoteVisible);
        panel.ShowLocalPanelCommand.Execute(null);
        Assert.IsTrue(panel.IsLocalVisible);
    }

    private sealed class SlowBackend : IFileBackend
    {
        private readonly LocalFileBackend _inner = new();
        public SlowBackend(string root) => Root = root;
        public string Root { get; }
        public bool IsRemote => true;
        public string Normalize(string path) => _inner.Normalize(path);
        public string Combine(string directory, string name) => _inner.Combine(directory, name);
        public string Parent(string path) => _inner.Parent(path);
        public Task<IReadOnlyList<FileEntry>> ListAsync(string path, CancellationToken cancellationToken = default) => _inner.ListAsync(path, cancellationToken);
        public Task<bool> ExistsAsync(string path, CancellationToken cancellationToken = default) => _inner.ExistsAsync(path, cancellationToken);
        public Task CreateDirectoryAsync(string path, CancellationToken cancellationToken = default) => _inner.CreateDirectoryAsync(path, cancellationToken);
        public Task RenameAsync(string path, string newName, CancellationToken cancellationToken = default) => _inner.RenameAsync(path, newName, cancellationToken);
        public Task DeleteAsync(FileEntry entry, CancellationToken cancellationToken = default) => _inner.DeleteAsync(entry, cancellationToken);
        public Task UploadAsync(string localPath, string remotePath, Action<long>? progress, CancellationToken cancellationToken = default) =>
            _inner.UploadAsync(localPath, remotePath, progress, cancellationToken);
        public async Task DownloadAsync(string remotePath, string localPath, Action<long>? progress, CancellationToken cancellationToken = default)
        {
            await Task.Delay(300, cancellationToken);
            await _inner.DownloadAsync(remotePath, localPath, progress, cancellationToken);
        }
    }
}
