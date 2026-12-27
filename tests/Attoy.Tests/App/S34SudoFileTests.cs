using System.Text;
using Attoy.App.Services;
using Attoy.App.ViewModels;

namespace Attoy.Tests.App;

[TestClass]
public sealed class S34SudoFileTests
{
    private string _dir = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-sudo-file-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public async Task Sudo_backend_lists_exists_downloads_with_fixed_commands_and_stdin_password()
    {
        const string listing = "total 8\n-rw-r--r-- 1 0 0 12 1766611200 shadow\n";
        var executor = new FakeSudoExecutor
        {
            Handler = (command, _, _) =>
            {
                if (command.Contains("ls -lAn", StringComparison.Ordinal))
                    return Ok(listing);
                if (command.Contains("cat -- '/etc/shadow'", StringComparison.Ordinal))
                    return Ok("root-secret");
                return new SudoCommandResult(1, [], "unexpected", false);
            },
        };
        var backend = new SudoFileBackend(executor, "pw-secret");
        var entries = await backend.ListAsync("/etc");
        Assert.HasCount(1, entries);
        Assert.AreEqual("shadow", entries[0].Name);
        Assert.AreEqual("/etc/shadow", entries[0].FullPath);
        Assert.AreEqual(12, entries[0].Size);
        var listCall = executor.Calls[^1];
        StringAssert.StartsWith(listCall.Command, "sudo -S -p '' -- sh -c");
        StringAssert.Contains(listCall.Command, "ls -lAn");
        StringAssert.Contains(listCall.Command, "'/etc'");
        Assert.DoesNotContain("pw-secret", listCall.Command);
        Assert.AreEqual("pw-secret\n", Encoding.UTF8.GetString(listCall.Stdin!));

        Assert.IsTrue(await backend.ExistsAsync("/etc/shadow"));
        Assert.IsFalse(await backend.ExistsAsync("/etc/missing"));

        var local = Path.Combine(_dir, "nested", "downloaded.txt");
        var progress = new List<long>();
        await backend.DownloadAsync("/etc/shadow", local, progress.Add);
        Assert.AreEqual("root-secret", await File.ReadAllTextAsync(local));
        Assert.AreEqual(11L, progress.Single());
        StringAssert.Contains(executor.Calls[^1].Command, "cat -- '/etc/shadow'");

        executor.Handler = (_, _, _) => new SudoCommandResult(1, [], "sudo: no password", false);
        var denied = await Assert.ThrowsExactlyAsync<IOException>(() => backend.ListAsync("/root"));
        StringAssert.Contains(denied.Message, "sudo 列目录失败");
        StringAssert.Contains(denied.Message, "no password");
        executor.Handler = (_, _, _) => new SudoCommandResult(-1, [], string.Empty, true);
        var truncated = await Assert.ThrowsExactlyAsync<IOException>(() => backend.DownloadAsync("/big", Path.Combine(_dir, "big"), null));
        StringAssert.Contains(truncated.Message, "超过上限");

        var quoted = Path.Combine(_dir, "it's.txt");
        executor.Handler = (_, _, _) => Ok("ok");
        await backend.DownloadAsync("/tmp/it's.txt", quoted, null);
        StringAssert.Contains(executor.Calls[^1].Command, "cat -- '/tmp/it'\\''s.txt'");
    }

    [TestMethod]
    public async Task Sudo_backend_mutates_with_validation_and_rejects_upload_or_root_delete()
    {
        const string listing = "total 8\n-rw-r--r-- 1 0 0 1 1766611200 a.txt\n-rw-r--r-- 1 0 0 1 1766611200 b.txt\n";
        var executor = new FakeSudoExecutor
        {
            Handler = (command, _, _) =>
            {
                if (command.Contains("ls -lAn", StringComparison.Ordinal))
                    return Ok(listing);
                return Ok(string.Empty);
            },
        };
        var backend = new SudoFileBackend(executor, "pw");

        await backend.CreateDirectoryAsync("/work/new");
        StringAssert.Contains(executor.Calls[^1].Command, "mkdir -p -- '/work/new'");
        executor.Handler = (command, _, _) =>
            command.Contains(": >", StringComparison.Ordinal)
                ? new SudoCommandResult(17, [], string.Empty, false)
                : Ok(string.Empty);
        var exists = await Assert.ThrowsExactlyAsync<IOException>(() => backend.CreateFileAsync("/work/new.txt"));
        StringAssert.Contains(exists.Message, "目标已存在");
        executor.Handler = (_, _, _) => Ok(string.Empty);
        await backend.CreateFileAsync("/work/new.txt");
        StringAssert.Contains(executor.Calls[^1].Command, ": >");
        StringAssert.Contains(executor.Calls[^1].Command, "/work/new.txt");

        var entry = new FileEntry("x", "/work/x", 1, FileEntryKind.File, "-rw-r--r--", null);
        await backend.DeleteAsync(entry);
        StringAssert.Contains(executor.Calls[^1].Command, "rm -rf -- '/work/x'");
        var rootDelete = await Assert.ThrowsExactlyAsync<IOException>(() =>
            backend.DeleteAsync(new FileEntry("/", "/", 0, FileEntryKind.Directory, "rwx", null)));
        StringAssert.Contains(rootDelete.Message, "拒绝");

        executor.Handler = (command, _, _) =>
            command.Contains("ls -lAn", StringComparison.Ordinal) ? Ok(listing) : Ok(string.Empty);
        var conflict = await Assert.ThrowsExactlyAsync<IOException>(() => backend.RenameAsync("/work/a.txt", "b.txt"));
        StringAssert.Contains(conflict.Message, "目标已存在");
        await backend.RenameAsync("/work/a.txt", "b.txt", overwrite: true);
        Assert.IsTrue(executor.Calls.Any(call => call.Command.Contains("rm -rf -- '/work/b.txt'", StringComparison.Ordinal)));
        StringAssert.Contains(executor.Calls[^1].Command, "mv -- '/work/a.txt' '/work/b.txt'");

        executor.Handler = (command, _, _) =>
            command.Contains("ls -lAn", StringComparison.Ordinal)
                ? Ok("drwxr-xr-x 2 0 0 64 1766611200 dir\n-rw-r--r-- 1 0 0 1 1766611200 a.txt\n")
                : Ok(string.Empty);
        var directoryTarget = await Assert.ThrowsExactlyAsync<IOException>(() =>
            backend.RenameAsync("/work/a.txt", "dir", overwrite: true));
        StringAssert.Contains(directoryTarget.Message, "目标目录");
        var invalidName = await Assert.ThrowsExactlyAsync<ArgumentException>(() =>
            backend.RenameAsync("/work/a.txt", "CON.txt"));
        StringAssert.Contains(invalidName.Message, "保留名称");
        var upload = await Assert.ThrowsExactlyAsync<NotSupportedException>(() =>
            backend.UploadAsync(Path.Combine(_dir, "a"), "/work/a", null));
        StringAssert.Contains(upload.Message, "上传");

        var panel = new FilePanelViewModel(_dir);
        Assert.IsFalse(panel.IsSudoElevated);
        Assert.IsFalse(panel.CanEnableSudo);
        Assert.IsFalse(await panel.EnableSudoAsync("pw"));
        StringAssert.Contains(panel.StatusMessage, "SSH");
        Assert.IsTrue(await panel.DisableSudoAsync());
    }

    private static SudoCommandResult Ok(string text) =>
        new(0, Encoding.UTF8.GetBytes(text), string.Empty, false);

    private sealed class FakeSudoExecutor : ISudoCommandExecutor
    {
        public List<(string Command, byte[]? Stdin, int MaxBytes)> Calls { get; } = [];
        public Func<string, byte[]?, int, SudoCommandResult> Handler { get; set; } = (_, _, _) => new SudoCommandResult(0, [], string.Empty, false);

        public Task<SudoCommandResult> RunAsync(string command, byte[]? stdin, int maxOutputBytes, CancellationToken cancellationToken = default)
        {
            Calls.Add((command, stdin?.ToArray(), maxOutputBytes));
            return Task.FromResult(Handler(command, stdin, maxOutputBytes));
        }
    }
}
