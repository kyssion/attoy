using System.IO.Compression;
using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.Core.Hosts;
using Attoy.Protocols.Ssh;
using Attoy.Remote;

namespace Attoy.Tests.App;

[TestClass]
public sealed class S34FileOperationsTests
{
    private string _dir = null!;
    private LocalFileBackend _local = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-file-ops-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _local = new LocalFileBackend();
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private string Write(string relative, string content = "x")
    {
        var path = Path.Combine(_dir, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    [TestMethod]
    public async Task Browser_creates_new_file_and_rejects_invalid_or_existing_names()
    {
        var browser = new FileBrowserViewModel(_local, _dir);
        await browser.InitializeAsync();
        await browser.CreateFileAsync("note.txt");
        Assert.IsTrue(File.Exists(Path.Combine(_dir, "note.txt")));
        StringAssert.Contains(browser.StatusMessage, "已新建文件");
        Assert.AreEqual("note.txt", browser.SelectedEntry?.Name);
        Assert.IsFalse(browser.HasError);

        await browser.CreateFileAsync("note.txt");
        Assert.IsTrue(browser.HasError);
        StringAssert.Contains(browser.ErrorMessage, "目标已存在");
        Assert.AreEqual(string.Empty, await File.ReadAllTextAsync(Path.Combine(_dir, "note.txt")));

        await browser.CreateFileAsync("../evil.txt");
        StringAssert.Contains(browser.ErrorMessage, "无效");
        Assert.IsFalse(File.Exists(Path.Combine(_dir, "..", "evil.txt")));
        await browser.CreateFileAsync("sub/file.txt");
        StringAssert.Contains(browser.ErrorMessage, "无效");
    }

    [TestMethod]
    public async Task Local_archives_round_trip_tar_gz_and_zip_with_folders_and_unicode_names()
    {
        Write(Path.Combine("project", "sub", "a.txt"), "nested-a");
        Write(Path.Combine("project", "中文.txt"), "中文");
        Directory.CreateDirectory(Path.Combine(_dir, "project", "empty"));
        Write("root.txt", "root-file");
        var browser = new FileBrowserViewModel(_local, _dir);
        await browser.InitializeAsync();
        browser.SetSelectedEntries(browser.FilteredEntries.Where(item => item.Name is "project" or "root.txt"));

        await browser.CreateArchiveAsync("bundle.tar.gz");
        Assert.IsFalse(browser.HasError, browser.ErrorMessage);
        Assert.IsTrue(File.Exists(Path.Combine(_dir, "bundle.tar.gz")));
        StringAssert.Contains(browser.StatusMessage, "已创建压缩包");
        Assert.AreEqual("bundle.tar.gz", browser.SelectedEntry?.Name);

        await browser.ExtractSelectedArchiveAsync();
        Assert.IsFalse(browser.HasError, browser.ErrorMessage);
        Assert.AreEqual("nested-a", await File.ReadAllTextAsync(Path.Combine(_dir, "bundle", "project", "sub", "a.txt")));
        Assert.AreEqual("中文", await File.ReadAllTextAsync(Path.Combine(_dir, "bundle", "project", "中文.txt")));
        Assert.IsTrue(Directory.Exists(Path.Combine(_dir, "bundle", "project", "empty")));
        Assert.AreEqual("root-file", await File.ReadAllTextAsync(Path.Combine(_dir, "bundle", "root.txt")));
        Assert.AreEqual("bundle", browser.SelectedEntry?.Name);

        browser.SelectedEntry = browser.FilteredEntries.First(item => item.Name == "bundle.tar.gz");
        await browser.ExtractSelectedArchiveAsync("bundle");
        Assert.IsTrue(browser.HasError);
        StringAssert.Contains(browser.ErrorMessage, "目标目录已存在");

        browser.SetSelectedEntries(browser.FilteredEntries.Where(item => item.Name is "project" or "root.txt"));
        await browser.CreateArchiveAsync("bundle.zip");
        Assert.IsFalse(browser.HasError, browser.ErrorMessage);
        Assert.IsTrue(File.Exists(Path.Combine(_dir, "bundle.zip")));
        await browser.ExtractSelectedArchiveAsync("bundle-zip");
        Assert.IsFalse(browser.HasError, browser.ErrorMessage);
        Assert.AreEqual("nested-a", await File.ReadAllTextAsync(Path.Combine(_dir, "bundle-zip", "project", "sub", "a.txt")));
        Assert.AreEqual("root-file", await File.ReadAllTextAsync(Path.Combine(_dir, "bundle-zip", "root.txt")));

        browser.SetSelectedEntries(browser.FilteredEntries.Where(item => item.Name == "root.txt"));
        await browser.CreateArchiveAsync("bad.rar");
        StringAssert.Contains(browser.ErrorMessage, "需以");
        browser.SetSelectedEntries(browser.FilteredEntries.Where(item => item.Name == "bundle.zip"));
        await browser.CreateArchiveAsync("bundle.zip");
        StringAssert.Contains(browser.ErrorMessage, "目标已存在");
    }

    [TestMethod]
    public async Task Local_archive_extraction_rejects_path_traversal_and_cleans_up()
    {
        Write("plain.txt", "ok");
        var zipPath = Path.Combine(_dir, "evil.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("../outside.txt");
            await using var stream = entry.Open();
            await using var writer = new StreamWriter(stream);
            writer.Write("escaped");
        }
        var browser = new FileBrowserViewModel(_local, _dir);
        await browser.InitializeAsync();
        browser.SelectedEntry = browser.FilteredEntries.First(item => item.Name == "evil.zip");
        await browser.ExtractSelectedArchiveAsync();
        Assert.IsTrue(browser.HasError);
        StringAssert.Contains(browser.ErrorMessage, "不安全");
        Assert.IsFalse(File.Exists(Path.Combine(_dir, "outside.txt")));
        Assert.IsFalse(Directory.Exists(Path.Combine(_dir, "evil")));
        Assert.IsFalse(Directory.EnumerateDirectories(_dir, ".evil.attoy-extract-*").Any());
    }

    [TestMethod]
    public void Remote_archive_commands_probe_tools_quote_paths_and_guard_conflicts()
    {
        var createTar = FileArchiveCommandBuilder.BuildCreate("/home/u", "out.tar.gz", ["a.txt", "it's"], ArchiveFormat.TarGz);
        StringAssert.Contains(createTar, "command -v tar");
        StringAssert.Contains(createTar, "gzip");
        StringAssert.Contains(createTar, "cd -- '/home/u'");
        StringAssert.Contains(createTar, "tar -czf './out.tar.gz' -- 'a.txt' 'it'\\''s'");
        StringAssert.Contains(createTar, "目标已存在");
        StringAssert.Contains(createTar, "rm -f -- './out.tar.gz'");

        var createZip = FileArchiveCommandBuilder.BuildCreate(".", "out.zip", ["a.txt"], ArchiveFormat.Zip);
        StringAssert.Contains(createZip, "command -v zip");
        StringAssert.Contains(createZip, "cd -- '.'");
        StringAssert.Contains(createZip, "zip -r -q './out.zip' -- 'a.txt'");

        var extractTar = FileArchiveCommandBuilder.BuildExtract("sub/out.tar.gz", "sub/out", ArchiveFormat.TarGz);
        StringAssert.Contains(extractTar, "command -v tar");
        StringAssert.Contains(extractTar, "tar -xf './sub/out.tar.gz' -C './sub/out'");
        StringAssert.Contains(extractTar, "mkdir -- './sub/out'");
        StringAssert.Contains(extractTar, "rm -rf -- './sub/out'");

        var extractZip = FileArchiveCommandBuilder.BuildExtract("out.zip", "out", ArchiveFormat.Zip);
        StringAssert.Contains(extractZip, "command -v unzip");
        StringAssert.Contains(extractZip, "缺少远端工具：unzip");
        StringAssert.Contains(extractZip, "unzip -q -n './out.zip' -d './out'");

        Assert.IsTrue(FileArchiveSupport.TryDetectFormat("A.TAR.GZ", out var tarFormat));
        Assert.AreEqual(ArchiveFormat.TarGz, tarFormat);
        Assert.IsTrue(FileArchiveSupport.TryDetectFormat("x.tgz", out _));
        Assert.IsTrue(FileArchiveSupport.TryDetectFormat("x.zip", out var zipFormat));
        Assert.AreEqual(ArchiveFormat.Zip, zipFormat);
        Assert.IsFalse(FileArchiveSupport.TryDetectFormat("x.rar", out _));
        Assert.AreEqual("bundle", FileArchiveSupport.SuggestFolderName("bundle.tar.gz"));
        Assert.AreEqual("notes", FileArchiveSupport.SuggestFolderName("notes.zip"));
    }

    [TestMethod]
    public async Task Remote_archive_operations_surface_missing_tool_and_existing_destination_errors()
    {
        var source = Write("a.txt", "payload");
        var entry = (await _local.ListAsync(_dir)).Single(item => item.Name == "a.txt");
        var executor = new RecordingExecutor
        {
            Result = new RemoteCommandResult(127, string.Empty, "缺少远端工具：zip", false),
        };
        var zipTarget = Path.Combine(_dir, "out.zip");
        var error = await Assert.ThrowsExactlyAsync<IOException>(() =>
            FileArchiveRemoteOperations.CreateAsync(executor, _local, zipTarget, [entry], ArchiveFormat.Zip));
        StringAssert.Contains(error.Message, "缺少远端工具：zip");
        StringAssert.Contains(executor.Commands[0], "command -v zip");
        Assert.IsFalse(File.Exists(zipTarget));

        var existing = Path.Combine(_dir, "existing");
        Directory.CreateDirectory(existing);
        executor.Commands.Clear();
        var conflict = await Assert.ThrowsExactlyAsync<IOException>(() =>
            FileArchiveRemoteOperations.ExtractAsync(executor, _local, source, existing, ArchiveFormat.TarGz));
        StringAssert.Contains(conflict.Message, "目标目录已存在");
        Assert.IsEmpty(executor.Commands);
    }

    [TestMethod]
    public async Task Properties_view_model_computes_file_and_recursive_folder_sizes()
    {
        Write(Path.Combine("folder", "a.txt"), "1234");
        Write(Path.Combine("folder", "sub", "b.txt"), "12");
        foreach (var entry in (await _local.ListAsync(_dir)).Where(item => item.Kind != FileEntryKind.Directory))
            File.Delete(entry.FullPath);
        var entries = await _local.ListAsync(_dir);
        var folder = entries.Single(item => item.Name == "folder");
        var properties = new FilePropertiesViewModel(_local, [folder]);
        Assert.AreEqual("属性 · folder", properties.Title);
        Assert.AreEqual("目录", properties.TypeText);
        Assert.AreEqual("正在计算…", properties.SizeText);
        await properties.LoadAsync();
        Assert.IsFalse(properties.HasError, properties.ErrorMessage);
        Assert.AreEqual("6 B", properties.SizeText);
        StringAssert.Contains(properties.FolderSummary, "2 个文件");
        StringAssert.Contains(properties.FolderSummary, "2 个目录");
        StringAssert.Contains(properties.FolderSummary, "6 B");
        StringAssert.Contains(properties.StatusMessage, "已计算文件夹大小");

        var filePath = Path.Combine(_dir, "folder", "a.txt");
        var fileEntry = new FileEntry("a.txt", filePath, 4, FileEntryKind.File, "rw-r--r--", DateTimeOffset.UtcNow);
        var fileProperties = new FilePropertiesViewModel(_local, [fileEntry]);
        Assert.AreEqual("4 B", fileProperties.SizeText);
        await fileProperties.LoadAsync();
        Assert.AreEqual("4 B", fileProperties.SizeText);
        Assert.IsFalse(fileProperties.HasFolderSummary);
        Assert.AreEqual("文件", fileProperties.TypeText);
        StringAssert.Contains(fileProperties.StatusMessage, "属性已更新");
    }

    [TestMethod]
    public async Task Remote_sftp_new_file_archive_and_extract_over_e2esshd_fixture()
    {
        var port = int.TryParse(Environment.GetEnvironmentVariable("ATTOY_SSH_IT_PORT"), out var p) ? p : 0;
        if (port == 0) Assert.Inconclusive("set ATTOY_SSH_IT_PORT to run e2esshd archive test");
        var localDir = Path.Combine(_dir, "fixture-local");
        Directory.CreateDirectory(localDir);
        var folderName = "attoy-ops-" + Guid.NewGuid().ToString("N")[..8];
        var host = new Host
        {
            Id = HostId.Create(HostProtocol.Ssh, "127.0.0.1", port, "spike"),
            Label = "fixture-file-ops",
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
        var panel = new FilePanelViewModel(localDir);
        await panel.InitializeAsync();
        await panel.AttachAsync(terminal);
        for (var i = 0; i < 100 && !panel.HasRemote; i++) await Task.Delay(50);
        Assert.IsTrue(panel.HasRemote, panel.ConnectionText);
        try
        {
            var remote = panel.RemoteBrowser!;
            await remote.Backend.CreateDirectoryAsync(folderName);
            await remote.NavigateAsync(folderName);
            await remote.CreateFileAsync("empty.txt");
            Assert.IsFalse(remote.HasError, remote.ErrorMessage);
            Assert.IsTrue(await remote.Backend.ExistsAsync(remote.Backend.Combine(remote.CurrentPath, "empty.txt")));
            await remote.CreateFileAsync("empty.txt");
            Assert.IsTrue(remote.HasError);
            StringAssert.Contains(remote.ErrorMessage, "目标已存在");

            var localPayload = Path.Combine(localDir, "payload.txt");
            await File.WriteAllTextAsync(localPayload, "remote-archive-payload");
            await panel.LocalBrowser.NavigateAsync(localDir);
            panel.LocalBrowser.SelectedEntry = panel.LocalBrowser.FilteredEntries.First(item => item.Name == "payload.txt");
            await panel.UploadSelectedAsync();
            await panel.TransferQueue.WaitForIdleAsync();
            Assert.AreEqual(TransferState.Completed, panel.TransferQueue.Items[^1].State, panel.TransferQueue.Items[^1].ErrorMessage);

            await remote.RefreshCommand.ExecuteAsync(null);
            remote.SetSelectedEntries(remote.FilteredEntries.Where(item => item.Name is "empty.txt" or "payload.txt"));
            await remote.CreateArchiveAsync("bundle.tar.gz");
            Assert.IsFalse(remote.HasError, remote.ErrorMessage + " cwd=" + remote.CurrentPath + " selected=" +
                string.Join(",", remote.GetSelectedEntries().Select(item => item.Entry.FullPath)));
            Assert.IsTrue(await remote.Backend.ExistsAsync(remote.Backend.Combine(remote.CurrentPath, "bundle.tar.gz")));
            remote.SelectedEntry = remote.FilteredEntries.First(item => item.Name == "bundle.tar.gz");
            await remote.ExtractSelectedArchiveAsync();
            Assert.IsFalse(remote.HasError, remote.ErrorMessage);
            var extractedRoot = remote.Backend.Combine(remote.CurrentPath, "bundle");
            Assert.IsTrue(await remote.Backend.ExistsAsync(remote.Backend.Combine(extractedRoot, "empty.txt")));
            var downloaded = Path.Combine(_dir, "archive-check.txt");
            await remote.Backend.DownloadAsync(remote.Backend.Combine(extractedRoot, "payload.txt"), downloaded, null);
            Assert.AreEqual("remote-archive-payload", await File.ReadAllTextAsync(downloaded));

            await remote.Backend.DeleteAsync(new FileEntry(folderName, folderName, 0, FileEntryKind.Directory, "rwxr-xr-x", null));
        }
        finally
        {
            terminal.Close();
        }
    }

    private sealed class RecordingExecutor : IRemoteCommandExecutor
    {
        public RemoteCommandResult Result { get; set; } = new(0, string.Empty, string.Empty, false);
        public List<string> Commands { get; } = [];

        public Task<RemoteCommandResult> RunAsync(string command, int maxOutputBytes, CancellationToken cancellationToken = default)
        {
            Commands.Add(command);
            return Task.FromResult(Result);
        }
    }
}
