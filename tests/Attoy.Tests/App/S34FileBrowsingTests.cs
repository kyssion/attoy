using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.Core.Hosts;
using Attoy.Infrastructure.Storage;
using Attoy.Protocols.Ssh;

namespace Attoy.Tests.App;

[TestClass]
public sealed class S34FileBrowsingTests
{
    private string _dir = null!;
    private LocalFileBackend _local = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-file-browsing-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _local = new LocalFileBackend();
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public async Task Breadcrumbs_follow_local_and_remote_navigation_and_toggle_path_input()
    {
        var deep = Path.Combine(_dir, "alpha", "beta");
        Directory.CreateDirectory(deep);
        var browser = new FileBrowserViewModel(_local, _dir);
        await browser.InitializeAsync();
        await browser.NavigateAsync(deep);
        Assert.IsGreaterThanOrEqualTo(3, browser.Breadcrumbs.Count);
        Assert.AreEqual("beta", browser.Breadcrumbs[^1].Name);
        Assert.AreEqual(deep, browser.Breadcrumbs[^1].Path);
        Assert.AreEqual("alpha", browser.Breadcrumbs[^2].Name);
        Assert.AreEqual(Path.Combine(_dir, "alpha"), browser.Breadcrumbs[^2].Path);
        await browser.NavigateBreadcrumbAsync(browser.Breadcrumbs[^2]);
        Assert.AreEqual(Path.Combine(_dir, "alpha"), browser.CurrentPath);
        Assert.AreEqual("alpha", browser.Breadcrumbs[^1].Name);

        Assert.IsFalse(browser.ShowBreadcrumb);
        Assert.AreEqual("面包屑", browser.BreadcrumbToggleLabel);
        browser.ToggleBreadcrumbCommand.Execute(null);
        Assert.IsTrue(browser.ShowBreadcrumb);
        Assert.AreEqual("路径", browser.BreadcrumbToggleLabel);
        browser.ToggleBreadcrumbCommand.Execute(null);
        Assert.IsFalse(browser.ShowBreadcrumb);

        var remote = new FileBrowserViewModel(new RelativeBackend(), ".");
        await remote.InitializeAsync();
        Assert.AreEqual("~", remote.Breadcrumbs[0].Name);
        Assert.AreEqual(".", remote.Breadcrumbs[0].Path);
        await remote.NavigateAsync("var/log");
        CollectionAssert.AreEqual(new[] { "~", "var", "log" }, remote.Breadcrumbs.Select(item => item.Name).ToList());
        CollectionAssert.AreEqual(new[] { ".", "var", "var/log" }, remote.Breadcrumbs.Select(item => item.Path).ToList());
        await remote.NavigateAsync("/");
        Assert.HasCount(1, remote.Breadcrumbs);
        Assert.AreEqual("/", remote.Breadcrumbs[0].Name);
        await remote.NavigateAsync(".");
        Assert.HasCount(1, remote.Breadcrumbs);
        Assert.AreEqual("~", remote.Breadcrumbs[0].Name);
        Assert.IsTrue(remote.Places.Any(place => !place.IsBookmark && place.Path == "."));
        Assert.IsTrue(remote.Places.Any(place => !place.IsBookmark && place.Path == "/"));
    }

    [TestMethod]
    public async Task Bookmarks_persist_filter_by_side_and_host_and_navigate_to_places()
    {
        var configDir = Path.Combine(_dir, "config");
        Directory.CreateDirectory(configDir);
        using var store = ConfigStore.Open(Path.Combine(configDir, "config.db"));
        var bookmarkStore = new FileBookmarkStore(store);
        var project = Path.Combine(_dir, "project");
        Directory.CreateDirectory(project);
        var browser = new FileBrowserViewModel(_local, _dir, bookmarkStore);
        await browser.InitializeAsync();
        Assert.IsTrue(browser.Places.Any(place => !place.IsBookmark && place.Name == "主目录"));
        await browser.NavigateAsync(project);
        browser.AddCurrentBookmark("项目");
        Assert.IsFalse(browser.HasError, browser.ErrorMessage);
        StringAssert.Contains(browser.StatusMessage, "已收藏位置：项目");
        Assert.HasCount(1, bookmarkStore.List());
        Assert.AreEqual(project, bookmarkStore.List()[0].LocalPath);
        Assert.IsNull(bookmarkStore.List()[0].RemotePath);
        var savedPlace = browser.Places.Single(place => place.IsBookmark);
        Assert.AreEqual("★ 项目", savedPlace.Label);
        Assert.AreSame(savedPlace, browser.SelectedPlace);

        await browser.NavigateAsync(_dir);
        browser.SelectedPlace = browser.Places.Single(place => place.IsBookmark && place.Name == "项目");
        await browser.GoToSelectedPlaceCommand.ExecuteAsync(null);
        Assert.IsFalse(browser.HasError, browser.ErrorMessage);
        Assert.AreEqual(project, browser.CurrentPath);
        StringAssert.Contains(browser.StatusMessage, "已前往位置：项目");

        // Store reload from the same ConfigStore local table preserves bookmarks.
        Assert.HasCount(1, new FileBookmarkStore(store).List());

        // Adding the same path again updates the existing bookmark instead of duplicating it.
        browser.AddCurrentBookmark("项目改名");
        Assert.HasCount(1, bookmarkStore.List());
        Assert.AreEqual("项目改名", bookmarkStore.List()[0].Name);

        var remoteA = new FileBrowserViewModel(new RelativeBackend(), "var", bookmarkStore, "host_a");
        await remoteA.InitializeAsync();
        remoteA.AddCurrentBookmark("日志");
        Assert.IsFalse(remoteA.HasError, remoteA.ErrorMessage);
        var remoteBookmark = bookmarkStore.List().Single(item => item.Name == "日志");
        Assert.AreEqual("var", remoteBookmark.RemotePath);
        Assert.IsNull(remoteBookmark.LocalPath);
        Assert.AreEqual("host_a", remoteBookmark.HostId);
        Assert.IsTrue(remoteA.Places.Any(place => place.IsBookmark && place.Name == "日志"));

        // Local side never lists remote bookmarks; another host hides host-scoped ones.
        Assert.IsFalse(browser.Places.Any(place => place.IsBookmark && place.Name == "日志"));
        var remoteB = new FileBrowserViewModel(new RelativeBackend(), ".", bookmarkStore, "host_b");
        remoteB.RefreshPlaces();
        Assert.IsFalse(remoteB.Places.Any(place => place.IsBookmark && place.Name == "日志"));

        bookmarkStore.Add(new FileBookmark { Name = "共享目录", RemotePath = "/shared" });
        remoteA.RefreshPlaces();
        remoteB.RefreshPlaces();
        Assert.IsTrue(remoteA.Places.Any(place => place.IsBookmark && place.Name == "共享目录"));
        Assert.IsTrue(remoteB.Places.Any(place => place.IsBookmark && place.Name == "共享目录"));
        Assert.IsFalse(browser.Places.Any(place => place.IsBookmark && place.Name == "共享目录"));

        remoteA.SelectedPlace = remoteA.Places.Single(place => place.IsBookmark && place.Name == "日志");
        remoteA.RemoveSelectedBookmarkCommand.Execute(null);
        Assert.IsFalse(remoteA.HasError, remoteA.ErrorMessage);
        Assert.IsFalse(bookmarkStore.List().Any(item => item.Name == "日志"));
        Assert.IsFalse(remoteA.Places.Any(place => place.BookmarkId == remoteBookmark.Id));

        browser.AddCurrentBookmark("   ");
        Assert.IsTrue(browser.HasError);
        StringAssert.Contains(browser.ErrorMessage, "收藏位置失败");
        Assert.ThrowsExactly<ArgumentException>(() => bookmarkStore.Add(new FileBookmark { Name = "only-name" }));
        Assert.ThrowsExactly<ArgumentException>(() => bookmarkStore.Add(new FileBookmark { Name = "bad", LocalPath = "a\nb" }));
    }

    [TestMethod]
    public async Task Paired_bookmark_navigates_both_panes_and_respects_host_scope()
    {
        var port = int.TryParse(Environment.GetEnvironmentVariable("ATTOY_SSH_IT_PORT"), out var p) ? p : 0;
        if (port == 0) Assert.Inconclusive("set ATTOY_SSH_IT_PORT to run e2esshd paired bookmark test");
        var localTarget = Path.Combine(_dir, "paired-local");
        Directory.CreateDirectory(localTarget);
        var localStart = Path.Combine(_dir, "paired-start");
        Directory.CreateDirectory(localStart);
        var host = new Host
        {
            Id = HostId.Create(HostProtocol.Ssh, "127.0.0.1", port, "spike"),
            Label = "fixture-bookmark",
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
        var bookmarkStore = new FileBookmarkStore();
        bookmarkStore.Add(new FileBookmark
        {
            Name = "配对文档",
            LocalPath = localTarget,
            RemotePath = "docs",
            HostId = host.Id,
        });
        bookmarkStore.Add(new FileBookmark
        {
            Name = "其他主机",
            LocalPath = localStart,
            RemotePath = "docs",
            HostId = "host_other",
        });
        var panel = new FilePanelViewModel(localStart, bookmarkStore: bookmarkStore);
        await panel.InitializeAsync();
        await panel.AttachAsync(terminal);
        for (var i = 0; i < 100 && !panel.HasRemote; i++) await Task.Delay(50);
        Assert.IsTrue(panel.HasRemote, panel.ConnectionText);
        try
        {
            var remote = panel.RemoteBrowser!;
            await remote.NavigateAsync(".");
            panel.LocalBrowser.RefreshPlaces();
            remote.RefreshPlaces();
            panel.LocalBrowser.SelectedPlace = panel.LocalBrowser.Places.Single(place => place.IsBookmark && place.Name == "配对文档");
            await panel.LocalBrowser.GoToSelectedPlaceCommand.ExecuteAsync(null);
            Assert.IsFalse(panel.LocalBrowser.HasError, panel.LocalBrowser.ErrorMessage);
            Assert.AreEqual(localTarget, panel.LocalBrowser.CurrentPath);
            Assert.AreEqual("docs", remote.CurrentPath);

            // Starting from the remote side moves the local pane back to its paired folder.
            await panel.LocalBrowser.NavigateAsync(localStart);
            remote.SelectedPlace = remote.Places.Single(place => place.IsBookmark && place.Name == "配对文档");
            await remote.GoToSelectedPlaceCommand.ExecuteAsync(null);
            Assert.IsFalse(remote.HasError, remote.ErrorMessage);
            Assert.AreEqual("docs", remote.CurrentPath);
            Assert.AreEqual(localTarget, panel.LocalBrowser.CurrentPath);

            // A bookmark scoped to another host does not move the remote pane.
            await remote.NavigateAsync(".");
            panel.LocalBrowser.RefreshPlaces();
            panel.LocalBrowser.SelectedPlace = panel.LocalBrowser.Places.Single(place => place.IsBookmark && place.Name == "其他主机");
            await panel.LocalBrowser.GoToSelectedPlaceCommand.ExecuteAsync(null);
            Assert.AreEqual(localStart, panel.LocalBrowser.CurrentPath);
            Assert.AreEqual(".", remote.CurrentPath);
            StringAssert.Contains(panel.StatusMessage, "其他主机");
        }
        finally
        {
            terminal.Close();
        }
    }

    [TestMethod]
    public async Task Directory_tree_lazily_lists_only_directories_and_navigates_to_nodes()
    {
        var backend = new RelativeBackend(new Dictionary<string, List<FileEntry>>
        {
            ["."] =
            [
                new FileEntry("alpha", "alpha", 0, FileEntryKind.Directory, "rwx", null),
                new FileEntry("beta", "beta", 0, FileEntryKind.Directory, "rwx", null),
                new FileEntry("readme.txt", "readme.txt", 5, FileEntryKind.File, "rw-", null),
            ],
            ["alpha"] =
            [
                new FileEntry("deep", "alpha/deep", 0, FileEntryKind.Directory, "rwx", null),
                new FileEntry("a.txt", "alpha/a.txt", 1, FileEntryKind.File, "rw-", null),
            ],
            ["alpha/deep"] =
            [
                new FileEntry("leaf.txt", "alpha/deep/leaf.txt", 1, FileEntryKind.File, "rw-", null),
            ],
        });
        var browser = new FileBrowserViewModel(backend, ".");
        await browser.InitializeAsync();
        Assert.HasCount(2, browser.TreeRoots);
        var homeRoot = browser.TreeRoots[0];
        Assert.AreEqual("~ (家目录)", homeRoot.Name);
        Assert.AreEqual(".", homeRoot.FullPath);
        Assert.HasCount(1, homeRoot.Children);
        Assert.IsTrue(homeRoot.Children[0].IsPlaceholder);

        await homeRoot.LoadChildrenAsync();
        CollectionAssert.AreEqual(new[] { "alpha", "beta" }, homeRoot.Children.Select(node => node.Name).ToList());
        Assert.IsFalse(homeRoot.Children.Any(node => node.IsPlaceholder));
        var alpha = homeRoot.Children[0];
        Assert.IsFalse(alpha.HasError);
        Assert.HasCount(1, alpha.Children);
        alpha.IsExpanded = true;
        await alpha.LoadChildrenAsync();
        CollectionAssert.AreEqual(new[] { "deep" }, alpha.Children.Select(node => node.Name).ToList());
        var deep = alpha.Children[0];
        await deep.LoadChildrenAsync();
        Assert.IsEmpty(deep.Children);
        await browser.NavigateToTreeNodeAsync(alpha);
        Assert.AreEqual("alpha", browser.CurrentPath);
        Assert.IsTrue(browser.Breadcrumbs.Any(item => item.Name == "alpha"));

        Assert.IsFalse(browser.IsTreeVisible);
        Assert.AreEqual("目录树", browser.TreeToggleLabel);
        browser.ToggleTreeCommand.Execute(null);
        Assert.IsTrue(browser.IsTreeVisible);
        Assert.AreEqual("隐藏树", browser.TreeToggleLabel);
        browser.RefreshTreeCommand.Execute(null);
        Assert.HasCount(2, browser.TreeRoots);
    }

    [TestMethod]
    public async Task Error_details_capture_backend_failures_and_clear_after_success()
    {
        var denied = Path.Combine(_dir, "denied");
        Directory.CreateDirectory(denied);
        var okDir = Path.Combine(_dir, "ok");
        Directory.CreateDirectory(okDir);
        var backend = new FailingBackend(denied);
        var browser = new FileBrowserViewModel(backend, _dir);
        await browser.InitializeAsync();
        await browser.NavigateAsync(denied);
        Assert.IsTrue(browser.HasError);
        StringAssert.Contains(browser.ErrorMessage, "读取目录失败");
        Assert.IsTrue(browser.HasErrorDetail);
        StringAssert.Contains(browser.ErrorDetail, "目标：" + denied);
        StringAssert.Contains(browser.ErrorDetail, "IOException");
        StringAssert.Contains(browser.ErrorDetail, "permission denied");
        Assert.AreEqual(_dir, browser.CurrentPath);

        await browser.NavigateAsync(okDir);
        Assert.IsFalse(browser.HasError);
        Assert.AreEqual(string.Empty, browser.ErrorMessage);
        Assert.IsFalse(browser.HasErrorDetail);
        Assert.AreEqual(string.Empty, browser.ErrorDetail);

        await browser.CreateFileAsync("new.txt");
        Assert.IsFalse(browser.HasError, browser.ErrorMessage);
        backend.FailCreateFile = true;
        await browser.CreateFileAsync("other.txt");
        Assert.IsTrue(browser.HasError);
        StringAssert.Contains(browser.ErrorMessage, "新建文件失败");
        StringAssert.Contains(browser.ErrorDetail, "IOException: create denied");
        StringAssert.Contains(browser.ErrorDetail, "other.txt");
    }

    private sealed class RelativeBackend : IFileBackend
    {
        private readonly Dictionary<string, List<FileEntry>> _entries;

        public RelativeBackend(Dictionary<string, List<FileEntry>>? entries = null) => _entries = entries ?? [];

        public bool IsRemote => true;
        public string Normalize(string path) => RemotePath.Normalize(path);
        public string Combine(string directory, string name) => RemotePath.Combine(directory, name);
        public string Parent(string path) => RemotePath.Parent(path);
        public Task<IReadOnlyList<FileEntry>> ListAsync(string path, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<FileEntry>>(_entries.TryGetValue(Normalize(path), out var entries) ? entries : []);
        public Task<bool> ExistsAsync(string path, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task CreateDirectoryAsync(string path, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RenameAsync(string path, string newName, bool overwrite = false, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DeleteAsync(FileEntry entry, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task UploadAsync(string localPath, string remotePath, Action<long>? progress, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DownloadAsync(string remotePath, string localPath, Action<long>? progress, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class FailingBackend : IFileBackend
    {
        private readonly LocalFileBackend _inner = new();
        private readonly string _deniedPath;

        public FailingBackend(string deniedPath) => _deniedPath = deniedPath;
        public bool FailCreateFile { get; set; }

        public bool IsRemote => false;
        public string Normalize(string path) => _inner.Normalize(path);
        public string Combine(string directory, string name) => _inner.Combine(directory, name);
        public string Parent(string path) => _inner.Parent(path);
        public Task<IReadOnlyList<FileEntry>> ListAsync(string path, CancellationToken cancellationToken = default)
        {
            if (string.Equals(Normalize(path), Normalize(_deniedPath), StringComparison.Ordinal))
                throw new IOException("permission denied");
            return _inner.ListAsync(path, cancellationToken);
        }
        public Task<bool> ExistsAsync(string path, CancellationToken cancellationToken = default) => _inner.ExistsAsync(path, cancellationToken);
        public Task CreateDirectoryAsync(string path, CancellationToken cancellationToken = default) => _inner.CreateDirectoryAsync(path, cancellationToken);
        public Task CreateFileAsync(string path, CancellationToken cancellationToken = default)
        {
            if (FailCreateFile) throw new IOException("create denied");
            return _inner.CreateFileAsync(path, cancellationToken);
        }
        public Task RenameAsync(string path, string newName, bool overwrite = false, CancellationToken cancellationToken = default) => _inner.RenameAsync(path, newName, overwrite, cancellationToken);
        public Task DeleteAsync(FileEntry entry, CancellationToken cancellationToken = default) => _inner.DeleteAsync(entry, cancellationToken);
        public Task UploadAsync(string localPath, string remotePath, Action<long>? progress, CancellationToken cancellationToken = default) =>
            _inner.UploadAsync(localPath, remotePath, progress, cancellationToken);
        public Task DownloadAsync(string remotePath, string localPath, Action<long>? progress, CancellationToken cancellationToken = default) =>
            _inner.DownloadAsync(remotePath, localPath, progress, cancellationToken);
    }
}
