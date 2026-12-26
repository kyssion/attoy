using Attoy.App.Services;
using Attoy.App.ViewModels;

namespace Attoy.Tests.App;

[TestClass]
public sealed class S34EditorWorkspaceTests
{
    private string _dir = null!;
    private LocalFileBackend _local = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-editor-workspace-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _local = new LocalFileBackend();
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public async Task Editor_workspace_adds_files_selects_closes_and_tracks_dirty_tabs()
    {
        var pathA = Path.Combine(_dir, "a.txt");
        var pathB = Path.Combine(_dir, "b.txt");
        await File.WriteAllTextAsync(pathA, "one\n");
        await File.WriteAllTextAsync(pathB, "two\n");
        var entryA = new FileEntry("a.txt", pathA, 4, FileEntryKind.File, "rw-r--r--", null);
        var entryB = new FileEntry("b.txt", pathB, 4, FileEntryKind.File, "rw-r--r--", null);
        using var workspace = new EditorWorkspaceViewModel();
        var first = await workspace.AddFileAsync(_local, entryA);
        Assert.HasCount(1, workspace.Editors);
        Assert.AreSame(first, workspace.SelectedEditor);
        Assert.AreEqual(1, workspace.TabCount);
        Assert.AreEqual(0, workspace.DirtyCount);
        Assert.IsTrue(workspace.HasEditors);
        Assert.AreEqual("a.txt — 编辑器", workspace.WindowTitle);
        Assert.AreEqual("1 个标签", workspace.TabSummary);

        var second = await workspace.AddFileAsync(_local, entryB);
        Assert.HasCount(2, workspace.Editors);
        Assert.AreSame(second, workspace.SelectedEditor);
        Assert.AreEqual("b.txt — 编辑器", workspace.WindowTitle);

        workspace.AddEditor(first);
        Assert.HasCount(2, workspace.Editors);
        Assert.AreSame(first, workspace.SelectedEditor);
        first.Text = "changed\n";
        Assert.IsTrue(first.IsDirty);
        Assert.AreEqual(1, workspace.DirtyCount);
        Assert.AreEqual("a.txt *", first.TabTitle);
        Assert.AreEqual("a.txt * — 编辑器", workspace.WindowTitle);
        StringAssert.Contains(workspace.TabSummary, "1 个未保存");

        Assert.IsTrue(workspace.CloseEditor(first));
        Assert.HasCount(1, workspace.Editors);
        Assert.AreSame(second, workspace.SelectedEditor);
        Assert.AreEqual(0, workspace.DirtyCount);
        Assert.IsFalse(workspace.CloseEditor(first));
        Assert.IsTrue(workspace.CloseEditor(second));
        Assert.IsFalse(workspace.HasEditors);
        Assert.IsNull(workspace.SelectedEditor);
        Assert.AreEqual("编辑器", workspace.WindowTitle);
        StringAssert.Contains(workspace.TabSummary, "0 个标签");
    }

    [TestMethod]
    public async Task Editor_workspace_keeps_error_tabs_and_rejects_external_edit_on_read_only()
    {
        var binaryPath = Path.Combine(_dir, "data.bin");
        await File.WriteAllBytesAsync(binaryPath, [1, 0, 2, 3]);
        var missingPath = Path.Combine(_dir, "missing.txt");
        using var workspace = new EditorWorkspaceViewModel();
        var binary = await workspace.AddFileAsync(_local,
            new FileEntry("data.bin", binaryPath, 4, FileEntryKind.File, "rw-r--r--", null));
        var missing = await workspace.AddFileAsync(_local,
            new FileEntry("missing.txt", missingPath, 0, FileEntryKind.File, "rw-r--r--", null));
        Assert.IsTrue(binary.IsReadOnly);
        StringAssert.Contains(binary.StatusMessage, "二进制");
        Assert.IsTrue(missing.HasError);
        StringAssert.Contains(missing.ErrorMessage, "读取文件失败");
        Assert.HasCount(2, workspace.Editors);
        Assert.IsFalse(await binary.StartExternalEditAsync("system"));
        StringAssert.Contains(binary.ErrorMessage, "只读");
    }
}
