using Attoy.App.Services;
using Attoy.App.ViewModels;

namespace Attoy.Tests.App;

[TestClass]
public sealed class S34EditorEditingOpsTests
{
    private string _dir = null!;
    private LocalFileBackend _local = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-editor-ops-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _local = new LocalFileBackend();
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public void Indent_selection_adds_and_removes_spaces_with_crlf_and_collapsed_caret()
    {
        var indented = EditorTextOperations.IndentSelection("a\nb\nc", 0, 3, 4, false);
        Assert.AreEqual("    a\n    b\nc", indented.Text);
        var outdented = EditorTextOperations.IndentSelection(indented.Text, 0, 12, 4, true);
        Assert.AreEqual("a\nb\nc", outdented.Text);

        var collapsed = EditorTextOperations.IndentSelection("a", 0, 0, 4, false);
        Assert.AreEqual("    a", collapsed.Text);
        Assert.AreEqual(4, collapsed.CaretIndex);
        var collapsedOut = EditorTextOperations.IndentSelection("    a", 4, 4, 4, true);
        Assert.AreEqual("a", collapsedOut.Text);
        Assert.AreEqual(0, collapsedOut.CaretIndex);
        Assert.AreEqual("a", EditorTextOperations.IndentSelection("a", 0, 0, 4, true).Text);

        var crlf = EditorTextOperations.IndentSelection("a\r\nb\r\n", 0, 6, 4, false);
        Assert.AreEqual("    a\r\n    b\r\n", crlf.Text);
        var crlfOut = EditorTextOperations.IndentSelection(crlf.Text, 0, 14, 4, true);
        Assert.AreEqual("a\r\nb\r\n", crlfOut.Text);
        Assert.AreEqual("a", EditorTextOperations.IndentSelection("\ta", 0, 1, 4, true).Text);
    }

    [TestMethod]
    public void Editor_tab_indent_paired_input_and_json_format()
    {
        var vm = new FileEditorViewModel(_local,
            new FileEntry("data.json", "/tmp/data.json", 0, FileEntryKind.File, "rw-r--r--", null))
        {
            Text = "{\"a\":1}",
        };
        Assert.IsTrue(vm.IsJson);
        var selections = new List<(int Start, int Length)>();
        vm.SelectRequested += (start, length) => selections.Add((start, length));
        vm.UpdateCaret(0, 0, vm.Text.Length);
        vm.IndentSelection();
        Assert.AreEqual("    {\"a\":1}", vm.Text);
        vm.OutdentSelection();
        Assert.AreEqual("{\"a\":1}", vm.Text);
        Assert.IsNotEmpty(selections);
        StringAssert.Contains(vm.StatusMessage, "已减少缩进");

        vm.Text = "ab";
        vm.UpdateCaret(1, 1, 1);
        Assert.IsTrue(vm.TryInsertPaired('(', ')'));
        Assert.AreEqual("a()b", vm.Text);
        Assert.AreEqual(2, vm.CaretIndex);
        Assert.AreEqual(2, vm.SelectionStart);
        StringAssert.Contains(vm.StatusMessage, "已插入配对");

        vm.Text = "ab";
        vm.UpdateCaret(1, 0, 2);
        Assert.IsTrue(vm.TryInsertPaired('[', ']'));
        Assert.AreEqual("[ab]", vm.Text);
        Assert.AreEqual(1, vm.SelectionStart);
        Assert.AreEqual(3, vm.SelectionEnd);
        StringAssert.Contains(vm.StatusMessage, "包裹");

        vm.Text = "{\"b\":2,\"a\":[1,2]}\n";
        vm.FormatJsonCommand.Execute(null);
        Assert.IsFalse(vm.HasError, vm.ErrorMessage);
        StringAssert.Contains(vm.Text, "\n  \"b\": 2");
        StringAssert.Contains(vm.Text, "[\n    1,\n    2\n  ]");
        StringAssert.EndsWith(vm.Text, "\n");
        Assert.IsTrue(vm.IsDirty);
        StringAssert.Contains(vm.StatusMessage, "已格式化 JSON");

        vm.Text = "{";
        vm.FormatJsonCommand.Execute(null);
        Assert.IsTrue(vm.HasError);
        StringAssert.Contains(vm.ErrorMessage, "JSON 解析失败");
        Assert.AreEqual("{", vm.Text);

        Assert.IsTrue(EditorTextOperations.TryFormatJson("{\"a\":1}\r\n", out var crlfJson, out var error), error);
        StringAssert.EndsWith(crlfJson, "\r\n");
        Assert.DoesNotContain("\n", crlfJson.Replace("\r\n", string.Empty));
    }
}
