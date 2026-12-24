using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.Protocols.Ssh;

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


    [TestMethod]
    public async Task Local_backend_resumes_from_partial_after_prefix_verification()
    {
        var source = Path.Combine(_dir, "source.bin");
        var bytes = new byte[200_000];
        new Random(42).NextBytes(bytes);
        await File.WriteAllBytesAsync(source, bytes);
        var target = Path.Combine(_dir, "up", "target.bin");
        var partial = target + ".attoy-part";
        Directory.CreateDirectory(Path.GetDirectoryName(partial)!);
        await File.WriteAllBytesAsync(partial, bytes[..50_000]);
        var reported = new List<long>();
        await _local.UploadResumableAsync(source, target, partial, reported.Add);
        CollectionAssert.AreEqual(bytes, await File.ReadAllBytesAsync(target));
        Assert.IsFalse(File.Exists(partial));
        Assert.IsGreaterThan(50_000, reported[0]); // resumed rather than restarting from zero

        // Wrong prefix in the partial file forces a restart from zero.
        var source2 = Path.Combine(_dir, "source2.bin");
        var bytes2 = new byte[100_000];
        new Random(7).NextBytes(bytes2);
        await File.WriteAllBytesAsync(source2, bytes2);
        var target2 = Path.Combine(_dir, "up", "target2.bin");
        await File.WriteAllBytesAsync(target2 + ".attoy-part", new byte[40_000]);
        await _local.UploadResumableAsync(source2, target2, target2 + ".attoy-part", null);
        CollectionAssert.AreEqual(bytes2, await File.ReadAllBytesAsync(target2));

        // Download resume works symmetrically.
        var download = Path.Combine(_dir, "down", "restored.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(download)!);
        await File.WriteAllBytesAsync(download + ".attoy-part", bytes[..10_000]);
        var downloadProgress = new List<long>();
        await _local.DownloadResumableAsync(source, download, download + ".attoy-part", downloadProgress.Add);
        CollectionAssert.AreEqual(bytes, await File.ReadAllBytesAsync(download));
        Assert.IsGreaterThan(10_000, downloadProgress[0]);
    }

    [TestMethod]
    public async Task Queue_pause_resume_keeps_partial_and_cancels_cleanly()
    {
        var source = Path.Combine(_dir, "slow-source.txt");
        await File.WriteAllTextAsync(source, "slow-payload");
        var target = Path.Combine(_dir, "slow-target.txt");
        var slow = new SlowBackend(Path.Combine(_dir, "slow-root"));
        var queue = new TransferQueueViewModel();
        var item = queue.Enqueue(TransferDirection.Download, slow, _local, source, target, 12);
        queue.Pause(item);
        await queue.WaitForIdleAsync();
        Assert.AreEqual(TransferState.Paused, item.State);
        Assert.IsTrue(item.CanResume);
        Assert.IsTrue(queue.Resume(item));
        await queue.WaitForIdleAsync();
        Assert.AreEqual(TransferState.Completed, item.State);
        Assert.AreEqual("slow-payload", await File.ReadAllTextAsync(target));

        var cancelTarget = Path.Combine(_dir, "cancel-target.txt");
        var cancelled = queue.Enqueue(TransferDirection.Download, slow, _local, source, cancelTarget, 12);
        queue.Cancel(cancelled);
        await queue.WaitForIdleAsync();
        Assert.AreEqual(TransferState.Cancelled, cancelled.State);
        Assert.IsFalse(File.Exists(cancelTarget));
    }

    [TestMethod]
    public async Task Sftp_backend_resumable_upload_and_download_over_e2esshd()
    {
        var port = int.TryParse(Environment.GetEnvironmentVariable("ATTOY_SSH_IT_PORT"), out var p) ? p : 0;
        if (port == 0) Assert.Inconclusive("set ATTOY_SSH_IT_PORT to run e2esshd SFTP resume test");
        var knownHosts = Path.Combine(_dir, "known_hosts");
        await using var session = new TmdsSshSession(new SshConnectOptions
        {
            Host = "127.0.0.1", Port = port, User = "spike", Password = "secret",
            KnownHostsPath = knownHosts,
            HostKeyVerifier = (_, _) => ValueTask.FromResult(SshHostKeyDecision.TrustAndSave),
        });
        await session.ConnectAsync();
        using var client = await session.OpenSftpAsync();
        var backend = new SftpFileBackend(client);
        var name = $"attoy-resume-{Guid.NewGuid():N}.bin";
        var source = Path.Combine(_dir, "sfx-source.bin");
        var payload = new byte[150_000];
        new Random(3).NextBytes(payload);
        await File.WriteAllBytesAsync(source, payload);
        var remotePartial = name + ".attoy-part";
        await client.WriteAllBytesAsync(remotePartial, payload.AsMemory(0, 30_000));
        var progress = new List<long>();
        await backend.UploadResumableAsync(source, name, remotePartial, progress.Add);
        CollectionAssert.AreEqual(payload, await client.ReadAllBytesAsync(name));
        Assert.IsGreaterThan(30_000, progress[0]);

        var local = Path.Combine(_dir, "sfx-download.bin");
        await File.WriteAllBytesAsync(local + ".attoy-part", payload.AsMemory(0, 20_000).ToArray());
        var downloadProgress = new List<long>();
        await backend.DownloadResumableAsync(name, local, local + ".attoy-part", downloadProgress.Add);
        CollectionAssert.AreEqual(payload, await File.ReadAllBytesAsync(local));
        Assert.IsGreaterThan(20_000, downloadProgress[0]);
        await client.DeleteFileAsync(name);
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
