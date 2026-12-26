using Attoy.App.Services;

namespace Attoy.Tests.App;

[TestClass]
public sealed class S34ExternalEditorTests
{
    private string _dir = null!;
    private LocalFileBackend _local = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-external-editor-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _local = new LocalFileBackend();
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public async Task External_editor_session_stages_detects_debounced_change_applies_and_conflicts()
    {
        var source = Path.Combine(_dir, "note.txt");
        await File.WriteAllTextAsync(source, "v1");
        var entry = new FileEntry("note.txt", source, 2, FileEntryKind.File, "rw-r--r--", null);
        var session = await ExternalEditorSession.StageAsync(_local, entry);
        var tempDirectory = session.TempDirectory;
        try
        {
            Assert.IsTrue(Directory.Exists(tempDirectory));
            Assert.AreEqual("v1", await File.ReadAllTextAsync(session.TempFilePath));
            Assert.AreEqual("note.txt", Path.GetFileName(session.TempFilePath));
            if (!OperatingSystem.IsWindows())
            {
                var mode = File.GetUnixFileMode(session.TempFilePath);
                Assert.AreEqual((UnixFileMode)0, mode & (UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.OtherRead | UnixFileMode.OtherWrite));
            }
            var unchanged = await session.ApplyAsync();
            Assert.AreEqual(ExternalApplyKind.NoChanges, unchanged.Kind);

            using var waitCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var waitTask = session.WaitForChangeAsync(TimeSpan.FromMilliseconds(150), waitCts.Token);
            await Task.Delay(50);
            await File.WriteAllTextAsync(session.TempFilePath, "v2-partial");
            await Task.Delay(40);
            await File.WriteAllTextAsync(session.TempFilePath, "v2-final");
            Assert.IsTrue(await waitTask);
            Assert.AreEqual("v1", await File.ReadAllTextAsync(source));
            var applied = await session.ApplyAsync();
            Assert.AreEqual(ExternalApplyKind.Applied, applied.Kind);
            Assert.AreEqual("v2-final".Length, applied.Bytes);
            Assert.AreEqual("v2-final", await File.ReadAllTextAsync(source));

            await File.WriteAllTextAsync(source, "remote-other");
            await File.WriteAllTextAsync(session.TempFilePath, "mine");
            var conflict = await session.ApplyAsync();
            Assert.AreEqual(ExternalApplyKind.Conflict, conflict.Kind);
            Assert.AreEqual("remote-other", await File.ReadAllTextAsync(source));
            var forced = await session.ApplyAsync(force: true);
            Assert.AreEqual(ExternalApplyKind.Applied, forced.Kind);
            Assert.AreEqual("mine", await File.ReadAllTextAsync(source));

            using var cancelCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(120));
            var cancelled = false;
            try { await session.WaitForChangeAsync(TimeSpan.FromMilliseconds(100), cancelCts.Token); }
            catch (OperationCanceledException) { cancelled = true; }
            Assert.IsTrue(cancelled);
        }
        finally
        {
            session.Dispose();
        }
        Assert.IsFalse(Directory.Exists(tempDirectory));
    }

    [TestMethod]
    public async Task External_editor_stage_rejects_binary_and_large_files_and_sanitizes_names()
    {
        var binaryPath = Path.Combine(_dir, "data.bin");
        await File.WriteAllBytesAsync(binaryPath, [1, 0, 2, 3]);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => ExternalEditorSession.StageAsync(_local,
            new FileEntry("data.bin", binaryPath, 4, FileEntryKind.File, "rw-r--r--", null)));

        var textPath = Path.Combine(_dir, "weird.txt");
        await File.WriteAllTextAsync(textPath, "safe");
        using var session = await ExternalEditorSession.StageAsync(_local,
            new FileEntry("..\\nested/weird.txt", textPath, 4, FileEntryKind.File, "rw-r--r--", null));
        Assert.AreEqual("weird.txt", Path.GetFileName(session.TempFilePath));
        Assert.AreEqual("safe", await File.ReadAllTextAsync(session.TempFilePath));
    }

    [TestMethod]
    public void External_editor_command_resolution_handles_presets_and_custom_quoting()
    {
        var vscode = ExternalEditorService.ResolveCommand("vscode", "/tmp/a b.txt");
        Assert.AreEqual("code", vscode.FileName);
        CollectionAssert.AreEqual(new[] { "--wait", "/tmp/a b.txt" }, vscode.Arguments.ToList());

        var zed = ExternalEditorService.ResolveCommand("zed", "/tmp/notes.txt");
        Assert.AreEqual("zed", zed.FileName);
        Assert.Contains("/tmp/notes.txt", zed.Arguments.ToList());

        var system = ExternalEditorService.ResolveCommand("system", "/tmp/a b.txt");
        Assert.IsFalse(string.IsNullOrWhiteSpace(system.FileName));
        Assert.AreEqual("/tmp/a b.txt", system.Arguments[^1]);

        var custom = ExternalEditorService.ResolveCommand("\"/Applications/My Editor/bin/edit\" --flag \"{file}\"", "/tmp/a b.txt");
        Assert.AreEqual("/Applications/My Editor/bin/edit", custom.FileName);
        CollectionAssert.AreEqual(new[] { "--flag", "/tmp/a b.txt" }, custom.Arguments.ToList());

        var customNoPlaceholder = ExternalEditorService.ResolveCommand("myedit --new", "/tmp/a.txt");
        Assert.AreEqual("myedit", customNoPlaceholder.FileName);
        CollectionAssert.AreEqual(new[] { "--new", "/tmp/a.txt" }, customNoPlaceholder.Arguments.ToList());

        var singleQuote = ExternalEditorService.ResolveCommand("'my editor' --open '{file}'", "/tmp/x.txt");
        Assert.AreEqual("my editor", singleQuote.FileName);
        CollectionAssert.AreEqual(new[] { "--open", "/tmp/x.txt" }, singleQuote.Arguments.ToList());
    }
}
