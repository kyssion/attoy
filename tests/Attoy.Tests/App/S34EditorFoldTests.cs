using Attoy.App.Services;
using Attoy.App.ViewModels;

namespace Attoy.Tests.App;

[TestClass]
public sealed class S34EditorFoldTests
{
    private LocalFileBackend _local = null!;

    [TestInitialize]
    public void Setup() => _local = new LocalFileBackend();

    [TestMethod]
    public void Fold_ranges_find_nested_braces_and_ignore_strings_line_and_block_comments()
    {
        const string code = "class A\n{\nvoid M()\n{\nif (x) {\nwork();\n}\n}\n}\n";
        var ranges = EditorTextOperations.FindFoldRanges(code);
        CollectionAssert.AreEqual(
            new[] { new EditorFoldRange(2, 9), new EditorFoldRange(4, 8), new EditorFoldRange(5, 7) },
            ranges.ToList());
        Assert.AreEqual(7, ranges[0].Span);
        Assert.AreEqual(2, ranges[2].Span);

        Assert.IsEmpty(EditorTextOperations.FindFoldRanges("void X() { return; }\n"));
        Assert.IsEmpty(EditorTextOperations.FindFoldRanges("if (x) {\nunclosed();\n"));
        Assert.IsEmpty(EditorTextOperations.FindFoldRanges(string.Empty));
        const string ignored = "// {\nvar s = \"}\";\n/* {\n} */\n{\n}\n";
        CollectionAssert.AreEqual(new[] { new EditorFoldRange(5, 6) }, EditorTextOperations.FindFoldRanges(ignored).ToList());
    }

    [TestMethod]
    public void Editor_fold_commands_toggle_fold_all_unfold_and_keep_canonical_text_read_only()
    {
        const string source = "class A\n{\nvoid M()\n{\nwork();\n}\n}\n";
        var vm = new FileEditorViewModel(_local,
            new FileEntry("sample.cs", "/tmp/sample.cs", 0, FileEntryKind.File, "rw-r--r--", null))
        {
            Text = source,
        };
        Assert.IsFalse(vm.HasFolds);
        Assert.IsFalse(vm.IsEditorReadOnly);
        Assert.AreEqual(source, vm.DisplayText);

        var line4 = EditorTextOperations.GetLineStartIndex(source, 4);
        vm.UpdateCaret(line4, line4, line4);
        vm.ToggleFoldCommand.Execute(null);
        Assert.IsTrue(vm.HasFolds);
        Assert.IsTrue(vm.IsEditorReadOnly);
        Assert.AreEqual(1, vm.FoldedRangeCount);
        Assert.AreEqual(source, vm.Text);
        Assert.AreEqual("class A\n{\nvoid M()\n{\n… (2 行已折叠)\n}\n", vm.DisplayText);
        Assert.DoesNotContain("work();", vm.DisplayText);
        StringAssert.Contains(vm.StatusMessage, "已折叠 1 个区域");
        StringAssert.Contains(vm.StatusMessage, "只读");

        vm.DisplayText = "changed while folded";
        Assert.AreEqual(source, vm.Text);
        Assert.AreEqual("class A\n{\nvoid M()\n{\n… (2 行已折叠)\n}\n", vm.DisplayText);
        Assert.IsFalse(vm.TryInsertPaired('(', ')'));
        Assert.IsFalse(vm.InsertNewLineWithAutoIndent());
        StringAssert.Contains(vm.CaretStatusText, "第 4 行");

        vm.FindText = "work();";
        Assert.IsTrue(vm.FindNextMatch());
        Assert.IsFalse(vm.HasFolds);
        Assert.AreEqual(source, vm.DisplayText);
        Assert.AreEqual(vm.Text, vm.DisplayText);
        Assert.IsFalse(vm.IsEditorReadOnly);

        vm.FoldAllCommand.Execute(null);
        Assert.IsTrue(vm.HasFolds);
        Assert.AreEqual(1, vm.FoldedRangeCount);
        StringAssert.Contains(vm.DisplayText, "… (5 行已折叠)");
        Assert.DoesNotContain("void M()", vm.DisplayText);
        vm.ToggleFoldCommand.Execute(null);
        Assert.IsFalse(vm.HasFolds);
        Assert.AreEqual(source, vm.DisplayText);

        vm.FoldAllCommand.Execute(null);
        vm.UnfoldAllCommand.Execute(null);
        Assert.IsFalse(vm.HasFolds);
        Assert.AreEqual(source, vm.DisplayText);
        StringAssert.Contains(vm.StatusMessage, "已展开全部折叠区域");

        vm.Text = "plain\n";
        vm.ToggleFoldCommand.Execute(null);
        Assert.IsFalse(vm.HasFolds);
        StringAssert.Contains(vm.StatusMessage, "没有可折叠");

        vm.Text = source;
        vm.FoldAllCommand.Execute(null);
        vm.Text = "changed\n";
        Assert.IsFalse(vm.HasFolds);
        Assert.AreEqual("changed\n", vm.DisplayText);
    }
}
