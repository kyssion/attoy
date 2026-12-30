using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.Protocols.Ssh;

namespace Attoy.Tests.App;

[TestClass]
public sealed class S34FileRenameConflictTests
{
    private string _dir = null!;
    private LocalFileBackend _local = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-rename-conflict-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _local = new LocalFileBackend();
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public async Task Browser_rename_conflict_requires_confirmation_and_overwrite_replaces_files()
    {
        var dir = Path.Combine(_dir, "local");
        Directory.CreateDirectory(dir);
        await File.WriteAllTextAsync(Path.Combine(dir, "a.txt"), "new-content");
        await File.WriteAllTextAsync(Path.Combine(dir, "b.txt"), "old-content");
        var browser = new FileBrowserViewModel(_local, dir);
        await browser.InitializeAsync();
        browser.SelectedEntry = browser.FilteredEntries.First(entry => entry.Name == "a.txt");

        Assert.IsFalse(await browser.RenameSelectedAsync("b.txt"));
        Assert.IsTrue(browser.HasRenameConflict);
        StringAssert.Contains(browser.ErrorMessage, "重命名冲突");
        StringAssert.Contains(browser.ErrorMessage, "b.txt");
        Assert.AreEqual("new-content", await File.ReadAllTextAsync(Path.Combine(dir, "a.txt")));
        Assert.AreEqual("old-content", await File.ReadAllTextAsync(Path.Combine(dir, "b.txt")));

        browser.CancelRenameConflict();
        Assert.IsFalse(browser.HasRenameConflict);
        Assert.IsFalse(browser.HasError);
        StringAssert.Contains(browser.StatusMessage, "已取消重命名");

        Assert.IsFalse(await browser.RenameSelectedAsync("a.txt"));
        Assert.IsFalse(browser.HasRenameConflict);
        Assert.IsFalse(browser.HasError);
        StringAssert.Contains(browser.StatusMessage, "名称未变");

        browser.SelectedEntry = browser.FilteredEntries.First(entry => entry.Name == "a.txt");
        Assert.IsTrue(await browser.RenameSelectedAsync("b.txt", overwrite: true));
        Assert.IsFalse(browser.HasRenameConflict);
        Assert.IsFalse(browser.HasError);
        Assert.IsFalse(File.Exists(Path.Combine(dir, "a.txt")));
        Assert.AreEqual("new-content", await File.ReadAllTextAsync(Path.Combine(dir, "b.txt")));
        StringAssert.Contains(browser.StatusMessage, "已重命名：a.txt → b.txt");

        await File.WriteAllTextAsync(Path.Combine(dir, "c.txt"), "c");
        var conflict = await Assert.ThrowsExactlyAsync<IOException>(() =>
            _local.RenameAsync(Path.Combine(dir, "c.txt"), "b.txt"));
        StringAssert.Contains(conflict.Message, "目标已存在");
        Assert.IsTrue(File.Exists(Path.Combine(dir, "c.txt")));
    }

    [TestMethod]
    public async Task Rename_overwrite_rejects_directory_targets_and_allows_plain_directory_rename()
    {
        var file = Path.Combine(_dir, "file.txt");
        var existing = Path.Combine(_dir, "existing.txt");
        var directory = Path.Combine(_dir, "folder");
        var moved = Path.Combine(_dir, "moved");
        await File.WriteAllTextAsync(file, "file");
        await File.WriteAllTextAsync(existing, "existing");
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, "child.txt"), "child");

        var targetDirectory = await Assert.ThrowsExactlyAsync<IOException>(() =>
            _local.RenameAsync(file, "folder", overwrite: true));
        StringAssert.Contains(targetDirectory.Message, "目标目录已存在");
        Assert.IsTrue(File.Exists(file));

        var sourceDirectory = await Assert.ThrowsExactlyAsync<IOException>(() =>
            _local.RenameAsync(directory, "existing.txt", overwrite: true));
        StringAssert.Contains(sourceDirectory.Message, "目录重命名不支持覆盖");
        Assert.IsTrue(File.Exists(Path.Combine(directory, "child.txt")));
        Assert.AreEqual("existing", await File.ReadAllTextAsync(existing));

        await _local.RenameAsync(directory, "moved");
        Assert.IsFalse(Directory.Exists(directory));
        Assert.AreEqual("child", await File.ReadAllTextAsync(Path.Combine(moved, "child.txt")));
        Assert.IsTrue(File.Exists(file));
    }

    [TestMethod]
    public async Task Remote_sftp_and_scp_backends_enforce_rename_conflict_and_overwrite_over_e2esshd()
    {
        var sftpPort = int.TryParse(Environment.GetEnvironmentVariable("ATTOY_SSH_IT_PORT"), out var sp) ? sp : 0;
        var scpPort = int.TryParse(Environment.GetEnvironmentVariable("ATTOY_SSH_IT_SCP_PORT"), out var cp) ? cp : 0;
        if (sftpPort == 0 || scpPort == 0)
            Assert.Inconclusive("set ATTOY_SSH_IT_PORT and ATTOY_SSH_IT_SCP_PORT to run e2esshd remote rename test");
        var knownHosts = Path.Combine(_dir, "known_hosts");
        await using (var sftpSession = new TmdsSshSession(new SshConnectOptions
        {
            Host = "127.0.0.1", Port = sftpPort, User = "spike", Password = "secret",
            KnownHostsPath = knownHosts,
            HostKeyVerifier = (_, _) => ValueTask.FromResult(SshHostKeyDecision.TrustAndSave),
        }))
        {
            await sftpSession.ConnectAsync();
            using var client = await sftpSession.OpenSftpAsync();
            await AssertRemoteRenameOverwriteAsync(new SftpFileBackend(client), "sftp");
        }
        await using (var scpSession = new TmdsSshSession(new SshConnectOptions
        {
            Host = "127.0.0.1", Port = scpPort, User = "spike", Password = "secret",
            KnownHostsPath = knownHosts,
            HostKeyVerifier = (_, _) => ValueTask.FromResult(SshHostKeyDecision.TrustAndSave),
        }))
        {
            await scpSession.ConnectAsync();
            await AssertRemoteRenameOverwriteAsync(new ScpFileBackend(scpSession), "scp");
        }
    }

    private async Task AssertRemoteRenameOverwriteAsync(IFileBackend backend, string prefix)
    {
        var tag = $"{prefix}-{Guid.NewGuid():N}";
        var sourceName = $"attoy-{tag}-src.txt";
        var targetName = $"attoy-{tag}-dst.txt";
        var fileSource = $"attoy-{tag}-file.txt";
        var directoryName = $"attoy-{tag}-dir";
        var directorySource = $"attoy-{tag}-srcdir";
        var localSource = Path.Combine(_dir, $"{prefix}-source.txt");
        var localTarget = Path.Combine(_dir, $"{prefix}-target.txt");
        await File.WriteAllTextAsync(localSource, "new-content");
        await File.WriteAllTextAsync(localTarget, "old-content");
        try
        {
            await backend.UploadAsync(localSource, sourceName, null);
            await backend.UploadAsync(localTarget, targetName, null);
            var conflict = await Assert.ThrowsExactlyAsync<IOException>(() =>
                backend.RenameAsync(sourceName, targetName));
            Assert.IsTrue(conflict.Message.Contains("目标已存在") ||
                          conflict.Message.Contains("destination exists", StringComparison.OrdinalIgnoreCase),
                conflict.Message);
            Assert.IsTrue(await backend.ExistsAsync(sourceName));
            Assert.IsTrue(await backend.ExistsAsync(targetName));

            await backend.RenameAsync(sourceName, targetName, overwrite: true);
            Assert.IsFalse(await backend.ExistsAsync(sourceName));
            Assert.IsTrue(await backend.ExistsAsync(targetName));
            var downloaded = Path.Combine(_dir, $"{prefix}-downloaded.txt");
            await backend.DownloadAsync(targetName, downloaded, null);
            Assert.AreEqual("new-content", await File.ReadAllTextAsync(downloaded));

            await File.WriteAllTextAsync(localSource, "atomic-content");
            await backend.UploadAtomicAsync(localSource, targetName, null);
            await backend.DownloadAsync(targetName, downloaded, null);
            Assert.AreEqual("atomic-content", await File.ReadAllTextAsync(downloaded));
            var leftovers = await backend.ListAsync(".");
            Assert.IsFalse(leftovers.Any(entry => entry.Name.Contains(tag, StringComparison.Ordinal) &&
                (entry.Name.Contains(".attoy-part-", StringComparison.Ordinal) || entry.Name.Contains(".attoy-bak-", StringComparison.Ordinal))));

            if (backend is SftpFileBackend sftp)
            {
                var stamp = new DateTimeOffset(2022, 3, 4, 5, 6, 7, TimeSpan.Zero);
                await sftp.SetLastWriteTimeAsync(targetName, stamp);
                var actual = await sftp.GetLastWriteTimeAsync(targetName);
                Assert.IsNotNull(actual);
                Assert.IsLessThan(2, Math.Abs((actual.Value - stamp).TotalSeconds), $"SFTP mtime mismatch: {actual:O}");
            }

            await backend.UploadAsync(localSource, fileSource, null);
            await backend.CreateDirectoryAsync(directoryName);
            var directoryTarget = await Assert.ThrowsExactlyAsync<IOException>(() =>
                backend.RenameAsync(fileSource, directoryName, overwrite: true));
            Assert.IsTrue(directoryTarget.Message.Contains("目录") ||
                          directoryTarget.Message.Contains("directory", StringComparison.OrdinalIgnoreCase),
                directoryTarget.Message);

            await backend.CreateDirectoryAsync(directorySource);
            var directorySourceConflict = await Assert.ThrowsExactlyAsync<IOException>(() =>
                backend.RenameAsync(directorySource, targetName, overwrite: true));
            Assert.IsTrue(directorySourceConflict.Message.Contains("目录") ||
                          directorySourceConflict.Message.Contains("directory", StringComparison.OrdinalIgnoreCase),
                directorySourceConflict.Message);
            Assert.IsTrue(await backend.ExistsAsync(directorySource));
        }
        finally
        {
            foreach (var name in new[] { sourceName, targetName, fileSource, directoryName, directorySource })
            {
                try
                {
                    var entries = await backend.ListAsync(".");
                    var match = entries.FirstOrDefault(entry => string.Equals(entry.Name, name, StringComparison.Ordinal));
                    if (match is not null) await backend.DeleteAsync(match);
                }
                catch (Exception) { }
            }
        }
    }
}
