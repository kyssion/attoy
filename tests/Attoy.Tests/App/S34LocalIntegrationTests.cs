using Attoy.App.Services;
using Attoy.App.ViewModels;

namespace Attoy.Tests.App;

[TestClass]
public sealed class S34LocalIntegrationTests
{
    private string _dir = null!;
    private LocalFileBackend _local = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-local-integration-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _local = new LocalFileBackend();
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public void File_manager_reveal_command_targets_native_apps_for_files_and_directories()
    {
        var file = Path.Combine(_dir, "note.txt");
        var folder = Path.Combine(_dir, "folder");
        File.WriteAllText(file, "note");
        Directory.CreateDirectory(folder);

        var macOSFile = FileManagerService.ResolveRevealCommand(file, FileManagerPlatform.MacOS);
        Assert.AreEqual("/usr/bin/open", macOSFile.FileName);
        CollectionAssert.AreEqual(new[] { "-R", file }, macOSFile.Arguments.ToList());
        var macOSFolder = FileManagerService.ResolveRevealCommand(folder, FileManagerPlatform.MacOS);
        Assert.AreEqual("/usr/bin/open", macOSFolder.FileName);
        CollectionAssert.AreEqual(new[] { folder }, macOSFolder.Arguments.ToList());

        var windowsFile = FileManagerService.ResolveRevealCommand(file, FileManagerPlatform.Windows);
        Assert.AreEqual("explorer.exe", windowsFile.FileName);
        CollectionAssert.AreEqual(new[] { "/select," + file }, windowsFile.Arguments.ToList());
        var windowsFolder = FileManagerService.ResolveRevealCommand(folder, FileManagerPlatform.Windows);
        Assert.AreEqual("explorer.exe", windowsFolder.FileName);
        CollectionAssert.AreEqual(new[] { folder }, windowsFolder.Arguments.ToList());

        var linuxFile = FileManagerService.ResolveRevealCommand(file, FileManagerPlatform.Linux);
        Assert.AreEqual("xdg-open", linuxFile.FileName);
        CollectionAssert.AreEqual(new[] { _dir }, linuxFile.Arguments.ToList());
        var linuxFolder = FileManagerService.ResolveRevealCommand(folder, FileManagerPlatform.Linux);
        Assert.AreEqual("xdg-open", linuxFolder.FileName);
        CollectionAssert.AreEqual(new[] { folder }, linuxFolder.Arguments.ToList());

        Assert.ThrowsExactly<FileNotFoundException>(() =>
            FileManagerService.ResolveRevealCommand(Path.Combine(_dir, "missing.txt"), FileManagerPlatform.MacOS));
        Assert.ThrowsExactly<ArgumentException>(() =>
            FileManagerService.ResolveRevealCommand(" ", FileManagerPlatform.MacOS));
    }

    [TestMethod]
    public async Task Browser_reveal_rejects_remote_and_handles_missing_local_paths()
    {
        var local = new FileBrowserViewModel(_local, _dir);
        await local.InitializeAsync();
        Assert.IsTrue(local.CanRevealInFileManager);
        var missing = Path.Combine(_dir, "missing.txt");
        Assert.IsFalse(await local.RevealInFileManagerAsync(missing));
        Assert.IsTrue(local.HasError);
        StringAssert.Contains(local.ErrorMessage, "打开系统文件管理器失败");
        StringAssert.Contains(local.ErrorMessage, "路径不存在");
        StringAssert.Contains(local.ErrorDetail, missing);

        var remote = new FileBrowserViewModel(new RemoteStubBackend(), ".");
        Assert.IsFalse(remote.CanRevealInFileManager);
        Assert.IsFalse(await remote.RevealInFileManagerAsync());
        Assert.IsTrue(remote.HasError);
        StringAssert.Contains(remote.ErrorMessage, "仅本地");
    }

    [TestMethod]
    public async Task File_name_validator_and_browser_enforce_portable_names()
    {
        Assert.AreEqual("normal.txt", FileNameValidator.Validate("normal.txt", "文件名"));
        Assert.AreEqual("中文 文件.txt", FileNameValidator.Validate("中文 文件.txt", "文件名"));
        Assert.AreEqual("console.txt", FileNameValidator.Validate("console.txt", "文件名"));
        foreach (var invalid in new[]
                 {
                     "", "   ", ".", "..", "CON", "con.txt", "PRN.tar.gz", "AUX.log", "NUL",
                     "COM1", "COM9.txt", "LPT1", "LPT9.tar.gz", "a<b", "a>b", "a:b", "a\"b",
                     "a/b", "a\\b", "a|b", "a?b", "a*b", "foo.", "foo ", "foo\u0001bar", new string('a', 256),
                 })
        {
            var error = Assert.ThrowsExactly<ArgumentException>(() => FileNameValidator.Validate(invalid, "文件名"));
            StringAssert.Contains(error.Message, "无效");
        }

        var browser = new FileBrowserViewModel(_local, _dir);
        await browser.InitializeAsync();
        await browser.CreateFileAsync("CON.txt");
        StringAssert.Contains(browser.ErrorMessage, "保留名称");
        Assert.IsFalse(File.Exists(Path.Combine(_dir, "CON.txt")));
        await browser.CreateFileAsync("bad:name.txt");
        StringAssert.Contains(browser.ErrorMessage, "非法字符");
        await browser.CreateFileAsync("trailing.");
        StringAssert.Contains(browser.ErrorMessage, "结尾");
        await browser.CreateFileAsync("bad\0name");
        StringAssert.Contains(browser.ErrorMessage, "控制字符");

        await browser.CreateDirectoryAsync("NUL");
        StringAssert.Contains(browser.ErrorMessage, "保留名称");
        await browser.CreateDirectoryAsync("good-dir");
        Assert.IsFalse(browser.HasError, browser.ErrorMessage);
        Assert.IsTrue(Directory.Exists(Path.Combine(_dir, "good-dir")));

        await browser.CreateFileAsync("normal.txt");
        Assert.IsFalse(browser.HasError, browser.ErrorMessage);
        browser.SelectedEntry = browser.FilteredEntries.First(entry => entry.Name == "normal.txt");
        Assert.IsFalse(await browser.RenameSelectedAsync("LPT1.txt"));
        StringAssert.Contains(browser.ErrorMessage, "保留名称");
        Assert.IsFalse(browser.HasRenameConflict);
        Assert.IsTrue(File.Exists(Path.Combine(_dir, "normal.txt")));
        Assert.IsTrue(await browser.RenameSelectedAsync("renamed.txt"));
        Assert.IsTrue(File.Exists(Path.Combine(_dir, "renamed.txt")));

        var remote = new FileBrowserViewModel(new RemoteStubBackend(), ".");
        await remote.CreateFileAsync("CON.txt");
        StringAssert.Contains(remote.ErrorMessage, "保留名称");
    }

    private sealed class RemoteStubBackend : IFileBackend
    {
        public bool IsRemote => true;
        public string Normalize(string path) => RemotePath.Normalize(path);
        public string Combine(string directory, string name) => RemotePath.Combine(directory, name);
        public string Parent(string path) => RemotePath.Parent(path);
        public Task<IReadOnlyList<FileEntry>> ListAsync(string path, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<FileEntry>>([]);
        public Task<bool> ExistsAsync(string path, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task CreateDirectoryAsync(string path, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RenameAsync(string path, string newName, bool overwrite = false, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DeleteAsync(FileEntry entry, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task UploadAsync(string localPath, string remotePath, Action<long>? progress, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DownloadAsync(string remotePath, string localPath, Action<long>? progress, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task CreateFileAsync(string path, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
