using Attoy.App.Services;
using Attoy.App.ViewModels;

namespace Attoy.Tests.App;

[TestClass]
public sealed class S34ForceDeleteTests
{
    private string _dir = null!;
    private LocalFileBackend _local = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-force-delete-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _local = new LocalFileBackend();
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public async Task Normal_delete_stops_on_first_error_while_force_continues_ignores_missing_and_keeps_failures_selected()
    {
        var normalDir = Path.Combine(_dir, "normal");
        Directory.CreateDirectory(normalDir);
        await File.WriteAllTextAsync(Path.Combine(normalDir, "a.txt"), "a");
        await File.WriteAllTextAsync(Path.Combine(normalDir, "denied.txt"), "denied");
        var normal = new FileBrowserViewModel(new PartialDeleteBackend("denied.txt"), normalDir);
        await normal.InitializeAsync();
        normal.SetSelectedEntries(normal.FilteredEntries);
        await normal.DeleteSelectedAsync();
        Assert.IsTrue(normal.HasError);
        StringAssert.Contains(normal.ErrorMessage, "删除失败");
        StringAssert.Contains(normal.ErrorDetail, "delete denied");
        StringAssert.Contains(normal.ErrorDetail, "denied.txt");
        Assert.IsFalse(File.Exists(Path.Combine(normalDir, "a.txt")));
        Assert.IsTrue(File.Exists(Path.Combine(normalDir, "denied.txt")));

        var forceDir = Path.Combine(_dir, "force");
        Directory.CreateDirectory(forceDir);
        await File.WriteAllTextAsync(Path.Combine(forceDir, "a.txt"), "a");
        await File.WriteAllTextAsync(Path.Combine(forceDir, "denied.txt"), "denied");
        await File.WriteAllTextAsync(Path.Combine(forceDir, "gone.txt"), "gone");
        var force = new FileBrowserViewModel(new PartialDeleteBackend("denied.txt"), forceDir);
        await force.InitializeAsync();
        force.SetSelectedEntries(force.FilteredEntries);
        File.Delete(Path.Combine(forceDir, "gone.txt"));
        await force.DeleteSelectedAsync(force: true);
        Assert.IsTrue(force.HasError);
        StringAssert.Contains(force.ErrorMessage, "1 项未能删除");
        StringAssert.Contains(force.ErrorDetail, "denied.txt");
        StringAssert.Contains(force.ErrorDetail, "delete denied");
        StringAssert.Contains(force.StatusMessage, "强制删除完成");
        StringAssert.Contains(force.StatusMessage, "已删除 1 项");
        StringAssert.Contains(force.StatusMessage, "忽略 1 项已不存在");
        StringAssert.Contains(force.StatusMessage, "1 项失败");
        Assert.IsFalse(File.Exists(Path.Combine(forceDir, "a.txt")));
        Assert.IsFalse(File.Exists(Path.Combine(forceDir, "gone.txt")));
        Assert.IsTrue(File.Exists(Path.Combine(forceDir, "denied.txt")));
        Assert.AreEqual(1, force.SelectedCount);
        Assert.AreEqual("denied.txt", force.SelectedEntry?.Name);
    }

    [TestMethod]
    public async Task Force_delete_all_success_reports_forced_mode_and_clears_selection()
    {
        await File.WriteAllTextAsync(Path.Combine(_dir, "x.txt"), "x");
        await File.WriteAllTextAsync(Path.Combine(_dir, "y.txt"), "y");
        var browser = new FileBrowserViewModel(_local, _dir);
        await browser.InitializeAsync();
        browser.SetSelectedEntries(browser.FilteredEntries);
        await browser.DeleteSelectedAsync(force: true);
        Assert.IsFalse(browser.HasError, browser.ErrorMessage);
        Assert.IsFalse(File.Exists(Path.Combine(_dir, "x.txt")));
        Assert.IsFalse(File.Exists(Path.Combine(_dir, "y.txt")));
        StringAssert.Contains(browser.StatusMessage, "强制删除完成：已删除 2 项");
        Assert.AreEqual(0, browser.SelectedCount);
        Assert.IsEmpty(browser.FilteredEntries);
        await browser.DeleteSelectedAsync(force: true);
        Assert.IsFalse(browser.HasError);
    }

    private sealed class PartialDeleteBackend : IFileBackend
    {
        private readonly LocalFileBackend _inner = new();
        private readonly string _deniedName;
        public PartialDeleteBackend(string deniedName) => _deniedName = deniedName;
        public bool IsRemote => false;
        public string Normalize(string path) => _inner.Normalize(path);
        public string Combine(string directory, string name) => _inner.Combine(directory, name);
        public string Parent(string path) => _inner.Parent(path);
        public Task<IReadOnlyList<FileEntry>> ListAsync(string path, CancellationToken cancellationToken = default) => _inner.ListAsync(path, cancellationToken);
        public Task<bool> ExistsAsync(string path, CancellationToken cancellationToken = default) => _inner.ExistsAsync(path, cancellationToken);
        public Task CreateDirectoryAsync(string path, CancellationToken cancellationToken = default) => _inner.CreateDirectoryAsync(path, cancellationToken);
        public Task RenameAsync(string path, string newName, bool overwrite = false, CancellationToken cancellationToken = default) =>
            _inner.RenameAsync(path, newName, overwrite, cancellationToken);
        public Task DeleteAsync(FileEntry entry, CancellationToken cancellationToken = default)
        {
            if (string.Equals(entry.Name, _deniedName, StringComparison.Ordinal))
                throw new UnauthorizedAccessException("delete denied");
            if (!File.Exists(entry.FullPath) && !Directory.Exists(entry.FullPath))
                throw new FileNotFoundException("already gone", entry.FullPath);
            return _inner.DeleteAsync(entry, cancellationToken);
        }
        public Task UploadAsync(string localPath, string remotePath, Action<long>? progress, CancellationToken cancellationToken = default) =>
            _inner.UploadAsync(localPath, remotePath, progress, cancellationToken);
        public Task DownloadAsync(string remotePath, string localPath, Action<long>? progress, CancellationToken cancellationToken = default) =>
            _inner.DownloadAsync(remotePath, localPath, progress, cancellationToken);
    }
}
