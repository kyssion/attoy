using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.Core.Hosts;
using Attoy.Core.Settings;
using Attoy.Infrastructure.Storage;

namespace Attoy.Tests.App;

[TestClass]
public sealed class S34DownloadDestinationTests
{
    private string _dir = null!;
    private LocalFileBackend _local = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-download-destination-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _local = new LocalFileBackend();
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public async Task Fixed_download_directory_and_archive_planning_control_download_targets()
    {
        var localDir = Path.Combine(_dir, "local");
        var remoteDir = Path.Combine(_dir, "remote");
        Directory.CreateDirectory(localDir);
        Directory.CreateDirectory(remoteDir);
        await File.WriteAllTextAsync(Path.Combine(remoteDir, "remote.txt"), "remote-data");
        var panel = await CreatePanelAsync(localDir, remoteDir);
        panel.RemoteServerAddress = "example.com";
        var fixedRoot = Path.Combine(_dir, "fixed-download");
        panel.DownloadDirectory = fixedRoot;
        SelectRemoteFile(panel, "remote.txt");
        await panel.DownloadSelectedAsync();
        await panel.TransferQueue.WaitForIdleAsync();
        var downloaded = panel.TransferQueue.Items[^1];
        Assert.AreEqual(TransferState.Completed, downloaded.State, downloaded.ErrorMessage);
        Assert.AreEqual("remote-data", await File.ReadAllTextAsync(Path.Combine(fixedRoot, "remote.txt")));
        Assert.IsFalse(File.Exists(Path.Combine(localDir, "remote.txt")));
        StringAssert.Contains(panel.StatusMessage, "已加入 1 个下载任务");

        await File.WriteAllTextAsync(Path.Combine(remoteDir, "archive.txt"), "archive-data");
        await panel.RemoteBrowser!.RefreshCommand.ExecuteAsync(null);
        SelectRemoteFile(panel, "archive.txt");
        panel.DownloadArchiveByServerDate = true;
        await panel.DownloadSelectedAsync();
        await panel.TransferQueue.WaitForIdleAsync();
        var expectedDir = DownloadArchivePlanner.Plan(fixedRoot, "example.com", DateTime.Now, true);
        Assert.IsTrue(File.Exists(Path.Combine(expectedDir, "archive.txt")));

        await File.WriteAllTextAsync(Path.Combine(remoteDir, "current.txt"), "current-data");
        await panel.RemoteBrowser.RefreshCommand.ExecuteAsync(null);
        SelectRemoteFile(panel, "current.txt");
        panel.DownloadArchiveByServerDate = false;
        panel.DownloadDirectory = string.Empty;
        await panel.DownloadSelectedAsync();
        await panel.TransferQueue.WaitForIdleAsync();
        Assert.AreEqual("current-data", await File.ReadAllTextAsync(Path.Combine(localDir, "current.txt")));

        panel.DownloadDirectory = fixedRoot;
        var clone = panel.CloneForTab(panel.TransferQueue);
        Assert.AreEqual(fixedRoot, clone.DownloadDirectory);
    }

    [TestMethod]
    public async Task Save_as_downloads_single_remote_file_replacing_confirmed_target()
    {
        var localDir = Path.Combine(_dir, "local");
        var remoteDir = Path.Combine(_dir, "remote");
        Directory.CreateDirectory(localDir);
        Directory.CreateDirectory(remoteDir);
        await File.WriteAllTextAsync(Path.Combine(remoteDir, "save.txt"), "save-new");
        await File.WriteAllTextAsync(Path.Combine(remoteDir, "other.txt"), "other");
        Directory.CreateDirectory(Path.Combine(remoteDir, "folder"));
        var panel = await CreatePanelAsync(localDir, remoteDir);
        SelectRemoteFile(panel, "save.txt");
        var chosenDir = Path.Combine(_dir, "chosen");
        Directory.CreateDirectory(chosenDir);
        var target = Path.Combine(chosenDir, "custom.dat");
        await File.WriteAllTextAsync(target, "old-content");
        panel.TransferQueue.ConflictPolicy = TransferConflictPolicy.KeepBoth;

        Assert.IsTrue(await panel.DownloadSelectedAsAsync(target));
        StringAssert.Contains(panel.StatusMessage, "另存为下载任务");
        await panel.TransferQueue.WaitForIdleAsync();
        var item = panel.TransferQueue.Items[^1];
        Assert.AreEqual(TransferState.Completed, item.State, item.ErrorMessage);
        Assert.AreEqual(TransferConflictPolicy.Replace, item.ConflictPolicyOverride);
        Assert.AreEqual("save-new", await File.ReadAllTextAsync(target));
        Assert.IsFalse(File.Exists(Path.Combine(chosenDir, "custom (1).dat")));

        var parentMissingTarget = Path.Combine(_dir, "nested", "deep", "saved.txt");
        SelectRemoteFile(panel, "save.txt");
        Assert.IsTrue(await panel.DownloadSelectedAsAsync(parentMissingTarget));
        await panel.TransferQueue.WaitForIdleAsync();
        Assert.AreEqual("save-new", await File.ReadAllTextAsync(parentMissingTarget));

        panel.RemoteBrowser!.SetSelectedEntries(panel.RemoteBrowser.FilteredEntries.Where(entry => entry.Name == "folder"));
        Assert.IsFalse(await panel.DownloadSelectedAsAsync(Path.Combine(_dir, "folder.bin")));
        StringAssert.Contains(panel.StatusMessage, "单个远程文件");

        panel.RemoteBrowser.SetSelectedEntries(panel.RemoteBrowser.FilteredEntries.Where(entry => !entry.IsDirectory));
        Assert.IsFalse(await panel.DownloadSelectedAsAsync(Path.Combine(_dir, "multi.bin")));
        StringAssert.Contains(panel.StatusMessage, "单个远程文件");

        SelectRemoteFile(panel, "save.txt");
        var directoryTarget = Path.Combine(_dir, "target-directory");
        Directory.CreateDirectory(directoryTarget);
        Assert.IsFalse(await panel.DownloadSelectedAsAsync(directoryTarget));
        StringAssert.Contains(panel.StatusMessage, "不能是目录");

        var noRemote = new FilePanelViewModel(localDir);
        Assert.IsFalse(await noRemote.DownloadSelectedAsAsync(Path.Combine(_dir, "no-remote.txt")));
        StringAssert.Contains(noRemote.StatusMessage, "SSH");
    }

    [TestMethod]
    public async Task Download_remote_path_handles_absolute_relative_directories_and_missing_files()
    {
        var localDir = Path.Combine(_dir, "local-link");
        var remoteDir = Path.Combine(_dir, "remote-link");
        var downloadDir = Path.Combine(_dir, "download-link");
        Directory.CreateDirectory(localDir);
        Directory.CreateDirectory(Path.Combine(remoteDir, "folder"));
        await File.WriteAllTextAsync(Path.Combine(remoteDir, "notes.txt"), "notes");
        await File.WriteAllTextAsync(Path.Combine(remoteDir, "folder", "nested.txt"), "nested");
        var panel = await CreatePanelAsync(localDir, remoteDir);
        panel.DownloadDirectory = downloadDir;

        await panel.DownloadRemotePathAsync(Path.Combine(remoteDir, "notes.txt"));
        await panel.TransferQueue.WaitForIdleAsync();
        Assert.AreEqual("notes", await File.ReadAllTextAsync(Path.Combine(downloadDir, "notes.txt")));

        File.Delete(Path.Combine(downloadDir, "notes.txt"));
        await panel.DownloadRemotePathAsync("notes.txt");
        await panel.TransferQueue.WaitForIdleAsync();
        Assert.AreEqual("notes", await File.ReadAllTextAsync(Path.Combine(downloadDir, "notes.txt")));

        await panel.DownloadRemotePathAsync(Path.Combine(remoteDir, "folder"));
        await panel.TransferQueue.WaitForIdleAsync();
        Assert.AreEqual("nested", await File.ReadAllTextAsync(Path.Combine(downloadDir, "folder", "nested.txt")));

        await panel.DownloadRemotePathAsync(Path.Combine(remoteDir, "missing.txt"));
        StringAssert.Contains(panel.StatusMessage, "不存在");
        var noRemote = new FilePanelViewModel(localDir);
        await noRemote.DownloadRemotePathAsync("notes.txt");
        StringAssert.Contains(noRemote.StatusMessage, "SSH");
    }

    [TestMethod]
    public async Task Download_directory_setting_persists_and_applies_to_file_panel()
    {
        var fixedRoot = Path.Combine(_dir, "fixed");
        using var store = ConfigStore.Open(Path.Combine(_dir, "config.db"));
        var settings = new SettingsService(store);
        var settingsVm = new SettingsPageViewModel(settings, _ => { });
        settingsVm.SftpDownloadDirectory = "  " + fixedRoot + "  ";
        Assert.AreEqual(fixedRoot, settings.GetString("sftp_download_directory"));
        var services = new AppServices(store, settings, new HostCatalog(store), _dir);
        using var main = new MainWindowViewModel(services);
        Assert.AreEqual(fixedRoot, main.Workspace.FilePanel.DownloadDirectory);
        var clone = main.Workspace.FilePanel.CloneForTab(main.Workspace.FilePanel.TransferQueue);
        Assert.AreEqual(fixedRoot, clone.DownloadDirectory);
        settingsVm.SftpDownloadDirectory = string.Empty;
        Assert.AreEqual(string.Empty, settings.GetString("sftp_download_directory"));
        await Task.CompletedTask;
    }

    private async Task<FilePanelViewModel> CreatePanelAsync(string localDir, string remoteDir)
    {
        var panel = new FilePanelViewModel(localDir);
        await panel.InitializeAsync();
        var remote = new FileBrowserViewModel(new LocalRemoteBackend(), remoteDir);
        await remote.InitializeAsync();
        panel.RemoteBrowser = remote;
        panel.HasRemote = true;
        return panel;
    }

    private static void SelectRemoteFile(FilePanelViewModel panel, string name)
    {
        var browser = panel.RemoteBrowser!;
        var item = browser.FilteredEntries.First(entry => entry.Name == name);
        browser.SetSelectedEntries([item]);
    }

    private sealed class LocalRemoteBackend : IFileBackend
    {
        private readonly LocalFileBackend _inner = new();
        public bool IsRemote => true;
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
    }
}
