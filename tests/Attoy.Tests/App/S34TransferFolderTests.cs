using System.Formats.Tar;
using System.Text.RegularExpressions;
using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.Core.Hosts;
using Attoy.Core.Settings;
using Attoy.Infrastructure.Storage;
using Attoy.Protocols.Ssh;
using Attoy.Remote;

namespace Attoy.Tests.App;

[TestClass]
public sealed class S34TransferFolderTests
{
    private string _dir = null!;
    private LocalFileBackend _local = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-transfer-folder-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _local = new LocalFileBackend();
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static string WriteFile(string root, string relative, string content)
    {
        var path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private static FileEntry FolderEntry(string path, string? name = null) =>
        new(name ?? Path.GetFileName(path), path, 0, FileEntryKind.Directory, "rwxr-xr-x", null);

    [TestMethod]
    public async Task Folder_scanner_skips_symlinks_and_enforces_item_and_depth_limits()
    {
        var root = Path.Combine(_dir, "project");
        Directory.CreateDirectory(root);
        WriteFile(root, "a.txt", "1234");
        WriteFile(root, Path.Combine("sub", "b.txt"), "12");
        WriteFile(root, Path.Combine("sub", "deep", "c.txt"), "1");
        Directory.CreateDirectory(Path.Combine(root, "empty"));
        var outside = Path.Combine(_dir, "outside");
        Directory.CreateDirectory(outside);
        WriteFile(outside, "secret.txt", "outside");
        var linkCreated = false;
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(root, "linkdir"), outside);
            linkCreated = true;
        }
        catch (Exception) { }

        var scan = await FolderTransferScanner.ScanAsync(_local, FolderEntry(root));
        Assert.AreEqual("project", scan.RootName);
        Assert.AreEqual(3, scan.FileCount);
        Assert.AreEqual(7, scan.TotalBytes);
        CollectionAssert.Contains(scan.Directories.ToList(), "sub");
        CollectionAssert.Contains(scan.Directories.ToList(), "sub/deep");
        CollectionAssert.Contains(scan.Directories.ToList(), "empty");
        Assert.AreEqual(linkCreated ? 1 : 0, scan.SkippedLinks);
        Assert.IsFalse(scan.Files.Any(file => file.RelativePath.Contains("secret", StringComparison.Ordinal)));
        Assert.IsFalse(scan.LimitReached);
        Assert.IsEmpty(scan.LimitReason);

        var limited = await FolderTransferScanner.ScanAsync(_local, FolderEntry(root), maxItems: 2);
        Assert.IsTrue(limited.LimitReached);
        Assert.AreEqual(2, limited.FileCount);
        StringAssert.Contains(limited.LimitReason, "上限");

        var shallow = await FolderTransferScanner.ScanAsync(_local, FolderEntry(root), maxDepth: 1);
        Assert.IsTrue(shallow.LimitReached);
        StringAssert.Contains(shallow.LimitReason, "层级");
        Assert.IsFalse(shallow.Files.Any(file => file.RelativePath == "sub/deep/c.txt"));
    }

    [TestMethod]
    public async Task Folder_upload_compresses_tar_gz_and_extracts_remotely()
    {
        var localRoot = Path.Combine(_dir, "project");
        Directory.CreateDirectory(localRoot);
        WriteFile(localRoot, "readme.txt", "hello-compressed");
        WriteFile(localRoot, Path.Combine("sub", "中文.txt"), "中文内容");
        Directory.CreateDirectory(Path.Combine(localRoot, "empty"));
        var remoteParent = Path.Combine(_dir, "remote");
        Directory.CreateDirectory(remoteParent);
        var scan = await FolderTransferScanner.ScanAsync(_local, FolderEntry(localRoot));
        var executor = new FakeRemoteExecutor();
        var queue = new TransferQueueViewModel();
        var item = queue.EnqueueFolder(TransferDirection.Upload, _local, _local, scan,
            Path.Combine(remoteParent, "project"), executor, compressFolder: true);
        await queue.WaitForIdleAsync();

        Assert.AreEqual(TransferState.Completed, item.State, item.ErrorMessage);
        Assert.IsTrue(item.IsFolder);
        Assert.AreEqual(2, item.FileCount);
        Assert.AreEqual(2, item.CompletedFiles);
        Assert.AreEqual(1.0, item.Progress);
        Assert.AreEqual("2/2 文件", item.FileCountText);
        Assert.IsTrue(item.HasFileCount);
        StringAssert.Contains(item.StatusDetail, "tar.gz");
        Assert.AreEqual(string.Empty, item.ArchiveStage);
        Assert.AreEqual("hello-compressed", await File.ReadAllTextAsync(Path.Combine(remoteParent, "project", "readme.txt")));
        Assert.AreEqual("中文内容", await File.ReadAllTextAsync(Path.Combine(remoteParent, "project", "sub", "中文.txt")));
        Assert.IsTrue(Directory.Exists(Path.Combine(remoteParent, "project", "empty")));
        Assert.IsEmpty(Directory.EnumerateFiles(remoteParent, ".attoy-upload-*"));
        Assert.IsTrue(executor.Commands.Any(command => command.Contains("command -v tar", StringComparison.Ordinal)));
        Assert.IsTrue(executor.Commands.Any(command => command.StartsWith("tar -xzf ", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task Folder_upload_falls_back_to_per_file_when_remote_tar_is_missing()
    {
        var localRoot = Path.Combine(_dir, "project");
        Directory.CreateDirectory(localRoot);
        WriteFile(localRoot, "a.txt", "fallback-a");
        WriteFile(localRoot, Path.Combine("sub", "b.txt"), "fallback-b");
        Directory.CreateDirectory(Path.Combine(localRoot, "empty"));
        var remoteParent = Path.Combine(_dir, "remote");
        Directory.CreateDirectory(remoteParent);
        var scan = await FolderTransferScanner.ScanAsync(_local, FolderEntry(localRoot));
        var executor = new FakeRemoteExecutor { TarAvailable = false };
        var queue = new TransferQueueViewModel();
        var item = queue.EnqueueFolder(TransferDirection.Upload, _local, _local, scan,
            Path.Combine(remoteParent, "project"), executor, compressFolder: true);
        await queue.WaitForIdleAsync();

        Assert.AreEqual(TransferState.Completed, item.State);
        Assert.AreEqual(2, item.CompletedFiles);
        StringAssert.Contains(item.StatusDetail, "回退");
        Assert.AreEqual("fallback-a", await File.ReadAllTextAsync(Path.Combine(remoteParent, "project", "a.txt")));
        Assert.AreEqual("fallback-b", await File.ReadAllTextAsync(Path.Combine(remoteParent, "project", "sub", "b.txt")));
        Assert.IsTrue(Directory.Exists(Path.Combine(remoteParent, "project", "empty")));
        Assert.IsEmpty(Directory.EnumerateFiles(remoteParent, ".attoy-upload-*"));
        Assert.IsTrue(executor.Commands.Any(command => command.Contains("command -v tar", StringComparison.Ordinal)));
        Assert.IsFalse(executor.Commands.Any(command => command.StartsWith("tar -xzf ", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task Folder_upload_extraction_failure_cleans_temp_archive_and_notifies_failure()
    {
        var localRoot = Path.Combine(_dir, "project");
        Directory.CreateDirectory(localRoot);
        WriteFile(localRoot, "a.txt", "payload");
        var remoteParent = Path.Combine(_dir, "remote");
        Directory.CreateDirectory(remoteParent);
        var scan = await FolderTransferScanner.ScanAsync(_local, FolderEntry(localRoot));
        var executor = new FakeRemoteExecutor { ExtractFails = true };
        var queue = new TransferQueueViewModel();
        var failed = new List<TransferItem>();
        queue.ItemFailed += item =>
        {
            lock (failed) failed.Add(item);
        };
        var item = queue.EnqueueFolder(TransferDirection.Upload, _local, _local, scan,
            Path.Combine(remoteParent, "project"), executor, compressFolder: true);
        await queue.WaitForIdleAsync();

        Assert.AreEqual(TransferState.Failed, item.State);
        StringAssert.Contains(item.ErrorMessage, "远端解压失败");
        StringAssert.Contains(item.ErrorMessage, "simulated failure");
        Assert.AreEqual(string.Empty, item.ArchiveStage);
        Assert.IsFalse(Directory.Exists(Path.Combine(remoteParent, "project")));
        Assert.IsEmpty(Directory.EnumerateFiles(remoteParent, ".attoy-upload-*"));
        lock (failed)
        {
            Assert.HasCount(1, failed);
            Assert.AreSame(item, failed[0]);
            StringAssert.Contains(failed[0].ErrorMessage, "远端解压失败");
        }
    }

    [TestMethod]
    public async Task Folder_download_and_conflict_policies_preserve_contents()
    {
        var remoteRoot = Path.Combine(_dir, "remote-project");
        Directory.CreateDirectory(remoteRoot);
        WriteFile(remoteRoot, "a.txt", "remote-a");
        WriteFile(remoteRoot, Path.Combine("sub", "b.txt"), "remote-b");
        Directory.CreateDirectory(Path.Combine(remoteRoot, "empty"));
        var scan = await FolderTransferScanner.ScanAsync(_local, FolderEntry(remoteRoot, "remote-project"));
        var queue = new TransferQueueViewModel();
        var downloadRoot = Path.Combine(_dir, "downloads");
        var item = queue.EnqueueFolder(TransferDirection.Download, _local, _local, scan,
            Path.Combine(downloadRoot, "remote-project"));
        await queue.WaitForIdleAsync();
        Assert.AreEqual(TransferState.Completed, item.State);
        Assert.AreEqual(2, item.CompletedFiles);
        Assert.AreEqual("remote-a", await File.ReadAllTextAsync(Path.Combine(downloadRoot, "remote-project", "a.txt")));
        Assert.AreEqual("remote-b", await File.ReadAllTextAsync(Path.Combine(downloadRoot, "remote-project", "sub", "b.txt")));
        Assert.IsTrue(Directory.Exists(Path.Combine(downloadRoot, "remote-project", "empty")));

        // Folder uploads resolve conflicts at folder level: Skip leaves existing folder alone, KeepBoth gets a numbered folder.
        var localRoot = Path.Combine(_dir, "upload-project");
        Directory.CreateDirectory(localRoot);
        WriteFile(localRoot, "a.txt", "NEW");
        var remoteParent = Path.Combine(_dir, "remote");
        Directory.CreateDirectory(Path.Combine(remoteParent, "upload-project"));
        WriteFile(Path.Combine(remoteParent, "upload-project"), "a.txt", "OLD");
        var uploadScan = await FolderTransferScanner.ScanAsync(_local, FolderEntry(localRoot, "upload-project"));
        queue.ConflictPolicy = TransferConflictPolicy.Skip;
        var skipped = queue.EnqueueFolder(TransferDirection.Upload, _local, _local, uploadScan,
            Path.Combine(remoteParent, "upload-project"), new FakeRemoteExecutor(), compressFolder: true);
        await queue.WaitForIdleAsync();
        Assert.AreEqual(TransferState.Skipped, skipped.State);
        Assert.AreEqual("OLD", await File.ReadAllTextAsync(Path.Combine(remoteParent, "upload-project", "a.txt")));

        queue.ConflictPolicy = TransferConflictPolicy.KeepBoth;
        var both = queue.EnqueueFolder(TransferDirection.Upload, _local, _local, uploadScan,
            Path.Combine(remoteParent, "upload-project"), new FakeRemoteExecutor(), compressFolder: true);
        await queue.WaitForIdleAsync();
        Assert.AreEqual(TransferState.Completed, both.State);
        Assert.AreEqual("NEW", await File.ReadAllTextAsync(Path.Combine(remoteParent, "upload-project (1)", "a.txt")));
        Assert.AreEqual("OLD", await File.ReadAllTextAsync(Path.Combine(remoteParent, "upload-project", "a.txt")));
    }

    [TestMethod]
    public async Task Queue_uses_non_resumable_fallback_for_scp_like_backends()
    {
        var source = WriteFile(_dir, "source.txt", "scp-fallback");
        var target = Path.Combine(_dir, "out", "source.txt");
        var backend = new NonResumableBackend();
        var queue = new TransferQueueViewModel();
        var upload = queue.Enqueue(TransferDirection.Upload, _local, backend, source, target, new FileInfo(source).Length);
        await queue.WaitForIdleAsync();
        Assert.AreEqual(TransferState.Completed, upload.State);
        Assert.AreEqual("scp-fallback", await File.ReadAllTextAsync(target));

        var downloadTarget = Path.Combine(_dir, "down", "source.txt");
        var download = queue.Enqueue(TransferDirection.Download, backend, _local, target, downloadTarget, new FileInfo(target).Length);
        await queue.WaitForIdleAsync();
        Assert.AreEqual(TransferState.Completed, download.State);
        Assert.AreEqual("scp-fallback", await File.ReadAllTextAsync(downloadTarget));
    }

    [TestMethod]
    public async Task Settings_and_failure_notification_wire_into_main_window()
    {
        var configDir = Path.Combine(_dir, "config");
        Directory.CreateDirectory(configDir);
        using var store = ConfigStore.Open(Path.Combine(configDir, "config.db"));
        var settings = new SettingsService(store);
        settings.Set("sftp_compress_folders", true);
        settings.Set("notifications_enabled", true);
        var services = new AppServices(store, settings, new HostCatalog(store), configDir);
        var notifier = new RecordingNotifier();
        using var vm = new MainWindowViewModel(services, notifier: notifier);
        Assert.IsTrue(vm.Workspace.FilePanel.CompressFolders);

        var missing = Path.Combine(_dir, "missing.txt");
        var target = Path.Combine(_dir, "out", "missing.txt");
        vm.Workspace.FilePanel.TransferQueue.Enqueue(TransferDirection.Upload,
            new LocalFileBackend(), new LocalFileBackend(), missing, target, 10);
        await vm.Workspace.FilePanel.TransferQueue.WaitForIdleAsync();
        Assert.AreEqual("传输失败", vm.ToastTitle);
        StringAssert.Contains(vm.ToastText, "missing.txt");
        StringAssert.Contains(vm.LastNotificationText, "失败");
        Assert.HasCount(1, notifier.Messages);
        StringAssert.Contains(notifier.Messages[0].Title, "传输失败");
        StringAssert.Contains(notifier.Messages[0].Body, "missing.txt");
    }

    [TestMethod]
    public async Task Compressed_folder_upload_extracts_over_e2esshd_fixture()
    {
        var port = int.TryParse(Environment.GetEnvironmentVariable("ATTOY_SSH_IT_PORT"), out var p) ? p : 0;
        if (port == 0) Assert.Inconclusive("set ATTOY_SSH_IT_PORT to run e2esshd compressed folder test");
        var localDir = Path.Combine(_dir, "fixture-local");
        Directory.CreateDirectory(localDir);
        var folderName = "attoy-folder-" + Guid.NewGuid().ToString("N")[..8];
        var localFolder = Path.Combine(localDir, folderName);
        Directory.CreateDirectory(localFolder);
        WriteFile(localFolder, Path.Combine("sub", "nested.txt"), "fixture-compressed-content");
        var host = new Host
        {
            Id = HostId.Create(HostProtocol.Ssh, "127.0.0.1", port, "spike"),
            Label = "fixture-compressed",
            Protocol = HostProtocol.Ssh,
            Address = "127.0.0.1",
            Port = port,
            User = "spike",
        };
        var options = new SshConnectOptions
        {
            Host = "127.0.0.1",
            Port = port,
            User = "spike",
            Password = "secret",
            KnownHostsPath = Path.Combine(_dir, "known_hosts"),
            HostKeyVerifier = (_, _) => ValueTask.FromResult(SshHostKeyDecision.TrustAndSave),
        };
        var terminal = new SshTerminalViewModel(host, options);
        await terminal.StartAsync();
        Assert.IsTrue(terminal.IsConnected, terminal.StatusText);
        var panel = new FilePanelViewModel(localDir) { CompressFolders = true };
        await panel.InitializeAsync();
        await panel.AttachAsync(terminal);
        for (var i = 0; i < 100 && !panel.HasRemote; i++) await Task.Delay(50);
        Assert.IsTrue(panel.HasRemote, panel.ConnectionText);
        try
        {
            var remote = panel.RemoteBrowser!;
            await remote.NavigateAsync(".");
            panel.LocalBrowser.SelectedEntry = panel.LocalBrowser.FilteredEntries.First(e => e.Name == folderName);
            await panel.UploadSelectedAsync();
            try { await panel.TransferQueue.WaitForIdleAsync(TimeSpan.FromSeconds(10)); }
            catch (TimeoutException)
            {
                var pending = panel.TransferQueue.Items.LastOrDefault();
                Assert.Fail($"Compressed upload timed out: state={pending?.State}; status={pending?.StatusDetail}; stage={pending?.ArchiveStage}; error={pending?.ErrorMessage}; panel={panel.StatusMessage}");
            }
            var item = panel.TransferQueue.Items[^1];
            Assert.AreEqual(TransferState.Completed, item.State, item.ErrorMessage);
            StringAssert.Contains(item.StatusDetail, "tar.gz");
            await remote.RefreshCommand.ExecuteAsync(null);
            var folderEntry = remote.FilteredEntries.FirstOrDefault(e => e.Name == folderName)?.Entry;
            Assert.IsNotNull(folderEntry, "remote folder was not extracted: " + panel.StatusMessage);
            var children = await remote.Backend.ListAsync(folderEntry!.FullPath);
            var sub = children.Single(entry => entry.Name == "sub");
            var nested = (await remote.Backend.ListAsync(sub.FullPath)).Single(entry => entry.Name == "nested.txt");
            var downloaded = Path.Combine(_dir, "fixture-check.txt");
            await remote.Backend.DownloadAsync(nested.FullPath, downloaded, null);
            Assert.AreEqual("fixture-compressed-content", await File.ReadAllTextAsync(downloaded));
            await remote.Backend.DeleteAsync(folderEntry);
        }
        finally
        {
            terminal.Close();
        }
    }

    [TestMethod]
    public async Task Compressed_folder_upload_falls_back_over_scp_only_fixture()
    {
        var port = int.TryParse(Environment.GetEnvironmentVariable("ATTOY_SSH_IT_SCP_PORT"), out var p) ? p : 0;
        if (port == 0) Assert.Inconclusive("set ATTOY_SSH_IT_SCP_PORT to run e2esshd SCP folder test");
        var localDir = Path.Combine(_dir, "scp-local");
        Directory.CreateDirectory(localDir);
        var folderName = "attoy-scp-folder-" + Guid.NewGuid().ToString("N")[..8];
        var localFolder = Path.Combine(localDir, folderName);
        WriteFile(localFolder, Path.Combine("sub", "nested.txt"), "scp-folder-content");
        var host = new Host
        {
            Id = HostId.Create(HostProtocol.Ssh, "127.0.0.1", port, "spike"),
            Label = "fixture-scp-folder",
            Protocol = HostProtocol.Ssh,
            Address = "127.0.0.1",
            Port = port,
            User = "spike",
            FileProtocol = HostFileProtocol.Scp,
        };
        var options = new SshConnectOptions
        {
            Host = "127.0.0.1",
            Port = port,
            User = "spike",
            Password = "secret",
            KnownHostsPath = Path.Combine(_dir, "known_hosts_scp"),
            HostKeyVerifier = (_, _) => ValueTask.FromResult(SshHostKeyDecision.TrustAndSave),
        };
        var terminal = new SshTerminalViewModel(host, options);
        await terminal.StartAsync();
        Assert.IsTrue(terminal.IsConnected, terminal.StatusText);
        var panel = new FilePanelViewModel(localDir) { CompressFolders = true };
        await panel.InitializeAsync();
        await panel.AttachAsync(terminal);
        for (var i = 0; i < 100 && !panel.HasRemote; i++) await Task.Delay(50);
        Assert.IsTrue(panel.HasRemote, panel.ConnectionText);
        try
        {
            var remote = panel.RemoteBrowser!;
            await remote.NavigateAsync(".");
            panel.LocalBrowser.SelectedEntry = panel.LocalBrowser.FilteredEntries.First(e => e.Name == folderName);
            await panel.UploadSelectedAsync();
            await panel.TransferQueue.WaitForIdleAsync(TimeSpan.FromSeconds(15));
            var item = panel.TransferQueue.Items[^1];
            Assert.AreEqual(TransferState.Completed, item.State, item.ErrorMessage);
            StringAssert.Contains(item.StatusDetail, "回退");
            Assert.IsTrue(await remote.Backend.ExistsAsync(folderName + "/sub/nested.txt"));
            var downloaded = Path.Combine(_dir, "scp-check.txt");
            await remote.Backend.DownloadAsync(folderName + "/sub/nested.txt", downloaded, null);
            Assert.AreEqual("scp-folder-content", await File.ReadAllTextAsync(downloaded));
            await remote.RefreshCommand.ExecuteAsync(null);
            var folderEntry = remote.FilteredEntries.FirstOrDefault(e => e.Name == folderName)?.Entry;
            if (folderEntry is not null) await remote.Backend.DeleteAsync(folderEntry);
        }
        finally
        {
            terminal.Close();
        }
    }

    private sealed class RecordingNotifier : ISystemNotifier
    {
        private readonly object _gate = new();
        private readonly List<(string Title, string Body)> _messages = [];
        public IReadOnlyList<(string Title, string Body)> Messages
        {
            get { lock (_gate) return _messages.ToList(); }
        }
        public void Notify(string title, string body)
        {
            lock (_gate) _messages.Add((title, body));
        }
    }

    /// <summary>Extracts tar.gz archives with .NET APIs to emulate a remote host that has tar/gzip.</summary>
    private sealed class FakeRemoteExecutor : IRemoteCommandExecutor
    {
        public bool TarAvailable { get; set; } = true;
        public bool ExtractFails { get; set; }
        public List<string> Commands { get; } = [];

        public Task<RemoteCommandResult> RunAsync(string command, int maxOutputBytes, CancellationToken cancellationToken = default)
        {
            lock (Commands) Commands.Add(command);
            if (command.Contains("command -v tar", StringComparison.Ordinal))
                return Task.FromResult(TarAvailable
                    ? new RemoteCommandResult(0, string.Empty, string.Empty, false)
                    : new RemoteCommandResult(127, string.Empty, "tar: not found", false));
            if (command.StartsWith("tar -xzf ", StringComparison.Ordinal))
            {
                var args = Regex.Matches(command, "'([^']*)'").Select(match => match.Groups[1].Value).ToList();
                if (ExtractFails)
                    return Task.FromResult(new RemoteCommandResult(2, string.Empty, "tar: simulated failure", false));
                if (args.Count < 2) return Task.FromResult(new RemoteCommandResult(2, string.Empty, "bad command", false));
                try
                {
                    ExtractTarGz(args[0], args[1]);
                    try { File.Delete(args[0]); } catch (IOException) { }
                    return Task.FromResult(new RemoteCommandResult(0, string.Empty, string.Empty, false));
                }
                catch (Exception ex)
                {
                    return Task.FromResult(new RemoteCommandResult(2, string.Empty, ex.Message, false));
                }
            }
            if (command.StartsWith("rm -f -- ", StringComparison.Ordinal))
            {
                foreach (Match match in Regex.Matches(command, "'([^']*)'"))
                {
                    try { if (File.Exists(match.Groups[1].Value)) File.Delete(match.Groups[1].Value); }
                    catch (IOException) { }
                }
                return Task.FromResult(new RemoteCommandResult(0, string.Empty, string.Empty, false));
            }
            return Task.FromResult(new RemoteCommandResult(0, string.Empty, string.Empty, false));
        }

        private static void ExtractTarGz(string archivePath, string targetDirectory)
        {
            var root = Path.GetFullPath(targetDirectory);
            using var file = File.OpenRead(archivePath);
            using var gzip = new System.IO.Compression.GZipStream(file, System.IO.Compression.CompressionMode.Decompress);
            using var reader = new TarReader(gzip);
            while (reader.GetNextEntry() is { } entry)
            {
                if (string.IsNullOrWhiteSpace(entry.Name)) continue;
                var destination = Path.GetFullPath(Path.Combine(root, entry.Name));
                if (!destination.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
                    !string.Equals(destination, root, StringComparison.Ordinal))
                    throw new InvalidDataException("archive entry escaped target directory");
                if (entry.EntryType == TarEntryType.Directory)
                {
                    Directory.CreateDirectory(destination);
                    continue;
                }
                var parent = Path.GetDirectoryName(destination);
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                entry.ExtractToFile(destination, overwrite: true);
            }
        }
    }

    private sealed class NonResumableBackend : IFileBackend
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
        public Task UploadResumableAsync(string localPath, string remotePath, string partialPath, Action<long>? progress, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("SCP 不支持断点续传");
        public Task DownloadResumableAsync(string remotePath, string localPath, string partialPath, Action<long>? progress, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("SCP 不支持断点续传");
    }
}
