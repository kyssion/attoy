using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.Core.Settings;
using Attoy.Infrastructure.Storage;
using Attoy.Protocols.Ssh;

namespace Attoy.Tests.App;

[TestClass]
[DoNotParallelize]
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


    [TestMethod]
    public async Task Browser_multi_select_copy_move_directories_and_rename_conflicts()
    {
        var sourceDir = Path.Combine(_dir, "src");
        var targetDir = Path.Combine(_dir, "dst");
        Directory.CreateDirectory(sourceDir);
        Directory.CreateDirectory(targetDir);
        File.WriteAllText(Path.Combine(sourceDir, "a.txt"), "A");
        File.WriteAllText(Path.Combine(sourceDir, "b.txt"), "B");
        Directory.CreateDirectory(Path.Combine(sourceDir, "nested"));
        File.WriteAllText(Path.Combine(sourceDir, "nested", "c.txt"), "C");

        var source = new FileBrowserViewModel(_local, sourceDir);
        await source.InitializeAsync();
        var target = new FileBrowserViewModel(_local, targetDir);
        await target.InitializeAsync();
        FileClipboard.Current.Clear();

        source.SetSelectedEntries(source.FilteredEntries.Where(e => e.Name is "a.txt" or "b.txt"));
        Assert.AreEqual(2, source.SelectedCount);
        StringAssert.Contains(source.SelectionText, "2");
        source.CopySelected(cut: false);
        await target.PasteIntoDirectoryAsync(targetDir);
        Assert.AreEqual("A", File.ReadAllText(Path.Combine(targetDir, "a.txt")));
        Assert.AreEqual("B", File.ReadAllText(Path.Combine(targetDir, "b.txt")));
        StringAssert.Contains(target.StatusMessage, "已粘贴 2");

        // Pasting again keeps both files using numbered conflict names.
        await target.PasteIntoDirectoryAsync(targetDir);
        Assert.IsTrue(File.Exists(Path.Combine(targetDir, "a (1).txt")));
        Assert.IsTrue(File.Exists(Path.Combine(targetDir, "b (1).txt")));

        // Cut/move a directory recursively and remove the source.
        source.SetSelectedEntries(source.FilteredEntries.Where(e => e.Name == "nested"));
        source.CopySelected(cut: true);
        await target.PasteIntoDirectoryAsync(targetDir);
        Assert.AreEqual("C", File.ReadAllText(Path.Combine(targetDir, "nested", "c.txt")));
        Assert.IsFalse(Directory.Exists(Path.Combine(sourceDir, "nested")));
        Assert.IsFalse(FileClipboard.Current.HasItems);

        // Delete multiple items at once.
        target.SetSelectedEntries(target.FilteredEntries.Where(e => e.Name is "a.txt" or "b.txt"));
        await target.DeleteSelectedAsync();
        Assert.IsFalse(File.Exists(Path.Combine(targetDir, "a.txt")));
        Assert.IsFalse(File.Exists(Path.Combine(targetDir, "b.txt")));
        StringAssert.Contains(target.StatusMessage, "已删除 2");
    }

    [TestMethod]
    public async Task Side_panel_width_is_clamped_adjustable_and_persisted()
    {
        using var store = ConfigStore.Open(Path.Combine(_dir, "config.db"));
        var settings = new SettingsService(store);
        settings.Set("sftp_panel_width", 500);
        var services = new AppServices(store, settings, new Attoy.Core.Hosts.HostCatalog(store), _dir);
        using var vm = new MainWindowViewModel(services);
        Assert.AreEqual(500, vm.Workspace.FilePanel.PanelWidth);
        vm.Workspace.FilePanel.WiderPanelCommand.Execute(null);
        Assert.AreEqual(540, vm.Workspace.FilePanel.PanelWidth);
        Assert.AreEqual(540, settings.GetInt("sftp_panel_width"));
        vm.Workspace.FilePanel.NarrowerPanelCommand.Execute(null);
        Assert.AreEqual(500, settings.GetInt("sftp_panel_width"));
        vm.Workspace.FilePanel.PanelWidth = 5000;
        Assert.AreEqual(900, vm.Workspace.FilePanel.PanelWidth);
        Assert.AreEqual(900, settings.GetInt("sftp_panel_width"));
        await Task.CompletedTask;
    }

    [TestMethod]
    public async Task File_panel_browses_uploads_and_downloads_over_e2esshd()
    {
        var port = int.TryParse(Environment.GetEnvironmentVariable("ATTOY_SSH_IT_PORT"), out var p) ? p : 0;
        if (port == 0) Assert.Inconclusive("set ATTOY_SSH_IT_PORT to run e2esshd file panel test");
        var localDir = Path.Combine(_dir, "panel-live-local");
        Directory.CreateDirectory(localDir);
        var uploadName = $"attoy-panel-{Guid.NewGuid():N}.txt";
        var uploadSource = Path.Combine(localDir, uploadName);
        await File.WriteAllTextAsync(uploadSource, "panel-live-upload");
        var host = new Attoy.Core.Hosts.Host
        {
            Id = Attoy.Core.Hosts.HostId.Create(Attoy.Core.Hosts.HostProtocol.Ssh, "127.0.0.1", port, "spike"),
            Label = "fixture", Protocol = Attoy.Core.Hosts.HostProtocol.Ssh,
            Address = "127.0.0.1", Port = port, User = "spike",
        };
        var options = new SshConnectOptions
        {
            Host = "127.0.0.1", Port = port, User = "spike", Password = "secret",
            KnownHostsPath = Path.Combine(_dir, "known_hosts"),
            HostKeyVerifier = (_, _) => ValueTask.FromResult(SshHostKeyDecision.TrustAndSave),
        };
        var terminal = new SshTerminalViewModel(host, options);
        await terminal.StartAsync();
        Assert.IsTrue(terminal.IsConnected, terminal.StatusText);
        var panel = new FilePanelViewModel(localDir);
        await panel.InitializeAsync();
        await panel.AttachAsync(terminal);
        for (var i = 0; i < 100 && !panel.HasRemote; i++) await Task.Delay(50);
        Assert.IsTrue(panel.HasRemote, panel.ConnectionText);
        var remote = panel.RemoteBrowser!;
        await remote.NavigateAsync(".");
        panel.LocalBrowser.SelectedEntry = panel.LocalBrowser.FilteredEntries.First(e => e.Name == uploadName);
        await panel.UploadSelectedAsync();
        await panel.TransferQueue.WaitForIdleAsync();
        Assert.AreEqual(Attoy.App.ViewModels.TransferState.Completed, panel.TransferQueue.Items[^1].State);
        Assert.IsTrue(await remote.Backend.ExistsAsync(uploadName));
        await remote.RefreshCommand.ExecuteAsync(null);
        remote.SelectedEntry = remote.FilteredEntries.First(e => e.Name == uploadName);
        // Download uses the panel's local current path; move local browser into a clean download dir.
        var downloadDir = Path.Combine(_dir, "panel-live-download");
        Directory.CreateDirectory(downloadDir);
        await panel.LocalBrowser.NavigateAsync(downloadDir);
        // Re-select the uploaded remote file after local navigation (selection independent).
        remote.SelectedEntry = remote.FilteredEntries.First(e => e.Name == uploadName);
        await panel.DownloadSelectedAsync();
        await panel.TransferQueue.WaitForIdleAsync();
        var downloaded = Path.Combine(downloadDir, uploadName);
        Assert.IsTrue(File.Exists(downloaded));
        Assert.AreEqual("panel-live-upload", await File.ReadAllTextAsync(downloaded));
        try { await remote.Backend.DeleteAsync(remote.FilteredEntries.First(e => e.Name == uploadName).Entry); } catch (Exception) { }
        terminal.Close();
    }


    [TestMethod]
    public async Task Browser_sorts_by_size_and_modified_and_settings_apply_to_panel()
    {
        var dir = Path.Combine(_dir, "sorting");
        Directory.CreateDirectory(dir);
        var older = Path.Combine(dir, "small.txt");
        var newer = Path.Combine(dir, "large.txt");
        await File.WriteAllTextAsync(older, "x");
        await File.WriteAllTextAsync(newer, new string('y', 100));
        File.SetLastWriteTimeUtc(older, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(newer, new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var browser = new FileBrowserViewModel(_local, dir);
        await browser.InitializeAsync();
        browser.CycleSortCommand.Execute(null);
        Assert.AreEqual(FileSortMode.Size, browser.SortMode);
        Assert.AreEqual("small.txt", browser.FilteredEntries[0].Name);
        browser.ToggleSortDirectionCommand.Execute(null);
        Assert.AreEqual("large.txt", browser.FilteredEntries[0].Name);
        browser.CycleSortCommand.Execute(null);
        Assert.AreEqual(FileSortMode.Modified, browser.SortMode);
        Assert.AreEqual("large.txt", browser.FilteredEntries[0].Name);
        browser.CycleSortCommand.Execute(null);
        Assert.AreEqual(FileSortMode.Name, browser.SortMode);

        using var store = ConfigStore.Open(Path.Combine(_dir, "sftp-settings.db"));
        var settings = new SettingsService(store);
        settings.Set("sftp_terminal_follow", true);
        settings.Set("sftp_parallel", 4);
        settings.Set("sftp_conflict_policy", "skip");
        var services = new AppServices(store, settings, new Attoy.Core.Hosts.HostCatalog(store), _dir);
        using var vm = new MainWindowViewModel(services);
        Assert.IsTrue(vm.Workspace.FilePanel.FollowTerminalDirectory);
        Assert.AreEqual(4, vm.Workspace.FilePanel.TransferQueue.Parallelism);
        Assert.AreEqual("skip", vm.Workspace.FilePanel.ConflictPolicyValue);
        Assert.AreEqual(TransferConflictPolicy.Skip, vm.Workspace.FilePanel.TransferQueue.ConflictPolicy);
    }


    [TestMethod]
    public async Task File_permissions_owner_parsing_chmod_and_symlink_delete_are_safe()
    {
        var dir = Path.Combine(_dir, "perm");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "secret.txt");
        await File.WriteAllTextAsync(file, "data");
        Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite, UnixPermissionParser.ParseMode("600"));
        Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead,
            UnixPermissionParser.ParseMode("rw-r--r--"));
        Assert.ThrowsExactly<ArgumentException>(() => UnixPermissionParser.ParseMode("999"));
        var owner = UnixPermissionParser.ParseOwner("1000:100");
        Assert.AreEqual((1000, 100), owner);
        Assert.AreEqual((1000, null), UnixPermissionParser.ParseOwner("1000:"));
        Assert.AreEqual((null, 50), UnixPermissionParser.ParseOwner(":50"));
        Assert.ThrowsExactly<ArgumentException>(() => UnixPermissionParser.ParseOwner("bad"));

        var browser = new FileBrowserViewModel(_local, dir);
        await browser.InitializeAsync();
        if (!OperatingSystem.IsWindows())
        {
            browser.SelectedEntry = browser.FilteredEntries.First(entry => entry.Name == "secret.txt");
            await browser.ChangePermissionsAsync("600");
            Assert.IsFalse(browser.HasError, browser.ErrorMessage);
            Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
        }
        browser.SelectedEntry = browser.FilteredEntries.First(entry => entry.Name == "secret.txt");
        await browser.ChangePermissionsAsync("bad");
        StringAssert.Contains(browser.ErrorMessage, "权限");

        if (!OperatingSystem.IsWindows())
        {
            var targetDir = Path.Combine(dir, "target-dir");
            Directory.CreateDirectory(targetDir);
            await File.WriteAllTextAsync(Path.Combine(targetDir, "keep.txt"), "keep");
            var link = Path.Combine(dir, "link-dir");
            File.CreateSymbolicLink(link, targetDir);
            await browser.RefreshCommand.ExecuteAsync(null);
            var linkEntry = browser.FilteredEntries.FirstOrDefault(entry => entry.Name == "link-dir");
            if (linkEntry is not null)
            {
                Assert.AreEqual(Attoy.App.Services.FileEntryKind.Link, linkEntry.Entry.Kind);
                browser.SelectedEntry = linkEntry;
                await browser.DeleteSelectedAsync();
                Assert.IsFalse(File.Exists(link));
                Assert.IsTrue(File.Exists(Path.Combine(targetDir, "keep.txt")));
            }
        }
    }

    [TestMethod]
    public async Task Paste_conflict_policy_skip_and_replace_behave_deterministically()
    {
        var srcDir = Path.Combine(_dir, "policy-src");
        var dstDir = Path.Combine(_dir, "policy-dst");
        Directory.CreateDirectory(srcDir);
        Directory.CreateDirectory(dstDir);
        await File.WriteAllTextAsync(Path.Combine(srcDir, "a.txt"), "NEW");
        await File.WriteAllTextAsync(Path.Combine(dstDir, "a.txt"), "OLD");
        var src = new FileBrowserViewModel(_local, srcDir);
        await src.InitializeAsync();
        var dst = new FileBrowserViewModel(_local, dstDir);
        await dst.InitializeAsync();
        src.SelectedEntry = src.FilteredEntries.First(entry => entry.Name == "a.txt");
        src.CopySelected(cut: false);

        dst.PasteConflictPolicy = TransferConflictPolicy.Skip;
        await dst.PasteIntoDirectoryAsync(dstDir);
        Assert.AreEqual("OLD", await File.ReadAllTextAsync(Path.Combine(dstDir, "a.txt")));
        StringAssert.Contains(dst.StatusMessage, "跳过 1");

        dst.PasteConflictPolicy = TransferConflictPolicy.Replace;
        await dst.PasteIntoDirectoryAsync(dstDir);
        Assert.AreEqual("NEW", await File.ReadAllTextAsync(Path.Combine(dstDir, "a.txt")));
        Assert.IsFalse(File.Exists(Path.Combine(dstDir, "a (1).txt")));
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
        public Task RenameAsync(string path, string newName, bool overwrite = false, CancellationToken cancellationToken = default) => _inner.RenameAsync(path, newName, overwrite, cancellationToken);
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
