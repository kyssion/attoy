using System.Text;
using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.Core.Hosts;
using Attoy.Protocols.Ssh;

namespace Attoy.Tests.Ssh;

[TestClass]
public sealed class ScpBackendTests
{
    private string _dir = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-scp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public void ParseListing_handles_epoch_and_date_formats_and_symlinks()
    {
        var output = """
            total 8
            -rw-r--r-- 1 1000 1000 12 1766611200 alpha.txt
            drwxr-xr-x 2 1000 1000 64 1766611200 docs
            lrwxrwxrwx 1 1000 1000 9 1766611200 link -> alpha.txt
            -rw-r--r-- 1 1000 1000 5 Dec 25 10:00 old style.txt
            """;
        var entries = ScpFileBackend.ParseListing("/home/motty", output);
        Assert.HasCount(4, entries);
        Assert.AreEqual("alpha.txt", entries[0].Name);
        Assert.AreEqual(12, entries[0].Size);
        Assert.AreEqual(FileEntryKind.File, entries[0].Kind);
        Assert.AreEqual("/home/motty/alpha.txt", entries[0].FullPath);
        Assert.AreEqual(FileEntryKind.Directory, entries[1].Kind);
        Assert.AreEqual(FileEntryKind.Link, entries[2].Kind);
        Assert.AreEqual("link", entries[2].Name);
        Assert.AreEqual("old style.txt", entries[3].Name);
    }

    [TestMethod]
    public void Host_file_protocol_roundtrips_through_catalog()
    {
        var dir = Path.Combine(_dir, "catalog");
        Directory.CreateDirectory(dir);
        using var store = Attoy.Infrastructure.Storage.ConfigStore.Open(Path.Combine(dir, "config.db"));
        var catalog = new HostCatalog(store);
        var saved = catalog.Add(new Host { Label = "scp-box", Address = "scp.example", User = "u", FileProtocol = HostFileProtocol.Scp });
        Assert.AreEqual(HostFileProtocol.Scp, catalog.Get(saved.Id)!.FileProtocol);
        var updated = catalog.Update(saved with { FileProtocol = HostFileProtocol.Sftp });
        Assert.AreEqual(HostFileProtocol.Sftp, catalog.Get(updated.Id)!.FileProtocol);
    }

    [TestMethod]
    public async Task Scp_backend_lists_downloads_uploads_renames_chmods_and_deletes_over_e2esshd()
    {
        var port = int.TryParse(Environment.GetEnvironmentVariable("ATTOY_SSH_IT_SCP_PORT"), out var p) ? p : 0;
        if (port == 0) Assert.Inconclusive("set ATTOY_SSH_IT_SCP_PORT to run e2esshd SCP backend test");
        var knownHosts = Path.Combine(_dir, "known_hosts");
        await using var session = new TmdsSshSession(new SshConnectOptions
        {
            Host = "127.0.0.1", Port = port, User = "spike", Password = "secret",
            KnownHostsPath = knownHosts,
            HostKeyVerifier = (_, _) => ValueTask.FromResult(SshHostKeyDecision.TrustAndSave),
        });
        await session.ConnectAsync();
        var backend = new ScpFileBackend(session);
        var entries = await backend.ListAsync(".");
        Assert.IsTrue(entries.Any(e => e.Name == "alpha.txt" && e.Kind == FileEntryKind.File), string.Join(", ", entries.Select(e => e.Name)));
        Assert.IsTrue(entries.Any(e => e.Name == "docs" && e.Kind == FileEntryKind.Directory));

        var downloaded = Path.Combine(_dir, "alpha-download.txt");
        await backend.DownloadAsync("alpha.txt", downloaded, null);
        StringAssert.Contains(await File.ReadAllTextAsync(downloaded), "alpha from sftp");

        var local = Path.Combine(_dir, "upload.txt");
        await File.WriteAllTextAsync(local, "scp upload payload");
        await backend.UploadAsync(local, "uploaded.txt", null);
        Assert.IsTrue(await backend.ExistsAsync("uploaded.txt"));
        await backend.RenameAsync("uploaded.txt", "renamed.txt");
        Assert.IsFalse(await backend.ExistsAsync("uploaded.txt"));
        Assert.IsTrue(await backend.ExistsAsync("renamed.txt"));
        await backend.SetPermissionsAsync("renamed.txt", "0600");
        await backend.CreateDirectoryAsync("newdir");
        var afterDir = await backend.ListAsync(".");
        Assert.IsTrue(afterDir.Any(e => e.Name == "newdir" && e.Kind == FileEntryKind.Directory));

        var renamed = afterDir.First(e => e.Name == "renamed.txt");
        await backend.DeleteAsync(renamed);
        Assert.IsFalse(await backend.ExistsAsync("renamed.txt"));
        var newDir = afterDir.First(e => e.Name == "newdir");
        await backend.DeleteAsync(newDir);
        Assert.IsFalse(await backend.ExistsAsync("newdir"));

        await Assert.ThrowsExactlyAsync<NotSupportedException>(() => backend.UploadResumableAsync(local, "x", "x.part", null));
        await Assert.ThrowsExactlyAsync<NotSupportedException>(() => backend.DownloadResumableAsync("alpha.txt", downloaded, downloaded + ".part", null));
    }

    [TestMethod]
    public async Task Ssh_terminal_auto_falls_back_to_scp_when_sftp_subsystem_is_unavailable()
    {
        var port = int.TryParse(Environment.GetEnvironmentVariable("ATTOY_SSH_IT_SCP_PORT"), out var p) ? p : 0;
        if (port == 0) Assert.Inconclusive("set ATTOY_SSH_IT_SCP_PORT to run e2esshd SCP fallback test");
        var host = new Host { Id = "host_scp_test", Label = "scp", Address = "127.0.0.1", Port = port, User = "spike", FileProtocol = HostFileProtocol.Auto };
        var options = new SshConnectOptions
        {
            Host = "127.0.0.1", Port = port, User = "spike", Password = "secret",
            KnownHostsPath = Path.Combine(_dir, "known_hosts_fallback"),
            HostKeyVerifier = (_, _) => ValueTask.FromResult(SshHostKeyDecision.TrustAndSave),
        };
        var vm = new SshTerminalViewModel(host, options);
        try
        {
            await vm.StartAsync();
            Assert.IsTrue(vm.IsConnected, vm.StatusText);
            var backend = await vm.GetFileBackendAsync();
            Assert.IsTrue(vm.IsUsingScp);
            Assert.IsInstanceOfType<ScpFileBackend>(backend);
            var entries = await backend.ListAsync(".");
            Assert.IsTrue(entries.Any(e => e.Name == "alpha.txt"));
        }
        finally { vm.Close(); }
    }
}
