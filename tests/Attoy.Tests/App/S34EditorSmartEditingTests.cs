using Attoy.App.Services;
using Attoy.App.ViewModels;

namespace Attoy.Tests.App;

[TestClass]
public sealed class S34EditorSmartEditingTests
{
    private string _dir = null!;
    private LocalFileBackend _local = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-editor-smart-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _local = new LocalFileBackend();
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public void Auto_indent_preserves_indent_uses_newline_style_and_splits_pairs()
    {
        var plain = EditorTextOperations.InsertNewLineWithIndent("    foo", 7, 7, 4, "\n");
        Assert.AreEqual("    foo\n    ", plain.Text);
        Assert.AreEqual(12, plain.CaretIndex);

        var opened = EditorTextOperations.InsertNewLineWithIndent("    if (x) {", 12, 12, 4, "\n");
        Assert.AreEqual("    if (x) {\n        ", opened.Text);
        Assert.AreEqual(21, opened.CaretIndex);

        var crlf = EditorTextOperations.InsertNewLineWithIndent("a\r\n\tfoo", 7, 7, 4, "\r\n");
        Assert.AreEqual("a\r\n\tfoo\r\n\t", crlf.Text);

        var split = EditorTextOperations.InsertNewLineWithIndent("{}", 1, 1, 4, "\n");
        Assert.AreEqual("{\n    \n}", split.Text);
        Assert.AreEqual(6, split.CaretIndex);

        var padded = EditorTextOperations.InsertNewLineWithIndent("if (x) {   }", 8, 8, 4, "\n");
        Assert.AreEqual("if (x) {\n    \n}", padded.Text);
        Assert.AreEqual(13, padded.CaretIndex);

        var replaced = EditorTextOperations.InsertNewLineWithIndent("abc", 0, 3, 4, "\n");
        Assert.AreEqual("\n", replaced.Text);
        Assert.AreEqual(1, replaced.CaretIndex);

        var colonIndented = EditorTextOperations.InsertNewLineWithIndent("  \"a\":", 6, 6, 4, "\n", true);
        Assert.AreEqual("  \"a\":\n      ", colonIndented.Text);
        var colonPlain = EditorTextOperations.InsertNewLineWithIndent("  \"a\":", 6, 6, 4, "\n", false);
        Assert.AreEqual("  \"a\":\n  ", colonPlain.Text);

        var multiLineSelection = EditorTextOperations.InsertNewLineWithIndent("a\nb\n}", 0, 3, 4, "\n", false);
        Assert.AreEqual("\n\n}", multiLineSelection.Text);
        Assert.IsTrue(EditorTextOperations.IsMatchingPair('(', ')'));
        Assert.IsFalse(EditorTextOperations.IsMatchingPair('(', ']'));
    }

    [TestMethod]
    public void Bracket_matching_supports_nesting_strings_and_unmatched_brackets()
    {
        Assert.IsTrue(EditorTextOperations.TryFindMatchingBracket("fn(a[1])", 2, out var open, out var close));
        Assert.AreEqual(2, open);
        Assert.AreEqual(7, close);
        Assert.IsTrue(EditorTextOperations.TryFindMatchingBracket("fn(a[1])", 4, out open, out close));
        Assert.AreEqual(4, open);
        Assert.AreEqual(6, close);
        Assert.IsTrue(EditorTextOperations.TryFindMatchingBracket("fn(a[1])", 8, out open, out close));
        Assert.AreEqual(2, open);
        Assert.AreEqual(7, close);
        Assert.IsTrue(EditorTextOperations.TryFindMatchingBracket("foo(\")\")", 3, out open, out close));
        Assert.AreEqual(3, open);
        Assert.AreEqual(7, close);
        Assert.IsTrue(EditorTextOperations.TryFindMatchingBracket("a /* ( */ (b)", 10, out open, out close));
        Assert.AreEqual(10, open);
        Assert.AreEqual(12, close);

        Assert.IsFalse(EditorTextOperations.TryFindMatchingBracket("(]", 0, out _, out _));
        Assert.IsTrue(EditorTextOperations.HasBracketAtCaret("(]", 0));
        Assert.IsFalse(EditorTextOperations.TryFindMatchingBracket("plain", 2, out _, out _));
        Assert.IsFalse(EditorTextOperations.HasBracketAtCaret("plain", 2));
        Assert.IsFalse(EditorTextOperations.TryFindMatchingBracket(string.Empty, 0, out _, out _));
    }

    [TestMethod]
    public async Task Editor_caret_status_newline_and_paired_skip_backspace()
    {
        var path = Path.Combine(_dir, "sample.cs");
        await File.WriteAllTextAsync(path, "fn(a)\r\n{\r\n}\r\n");
        var vm = new FileEditorViewModel(_local,
            new FileEntry("sample.cs", path, 14, FileEntryKind.File, "rw-r--r--", null));
        await vm.LoadAsync();
        Assert.AreEqual("第 1 行，第 1 列", vm.CaretStatusText);

        vm.UpdateCaret(2, 2, 2);
        Assert.AreEqual("第 1 行，第 3 列 · 匹配 ()", vm.CaretStatusText);
        vm.UpdateCaret(2, 0, 2);
        StringAssert.Contains(vm.CaretStatusText, "第 1 行，第 3 列");
        StringAssert.Contains(vm.CaretStatusText, "选中 2 字符");
        StringAssert.Contains(vm.CaretStatusText, "匹配 ()");
        vm.Text = "(]";
        vm.UpdateCaret(0, 0, 0);
        Assert.AreEqual("第 1 行，第 1 列 · 括号未匹配", vm.CaretStatusText);

        vm.Text = "if (x) {";
        vm.UpdateCaret(8, 8, 8);
        Assert.IsTrue(vm.InsertNewLineWithAutoIndent());
        Assert.AreEqual("if (x) {\r\n    ", vm.Text);
        Assert.AreEqual(14, vm.CaretIndex);
        Assert.AreEqual("第 2 行，第 5 列", vm.CaretStatusText);

        vm.Text = "{\r\n}";
        vm.UpdateCaret(1, 1, 1);
        Assert.IsTrue(vm.InsertNewLineWithAutoIndent());
        Assert.AreEqual("{\r\n    \r\n}", vm.Text);
        Assert.AreEqual(7, vm.CaretIndex);

        vm.Text = "()";
        vm.UpdateCaret(1, 1, 1);
        Assert.IsTrue(vm.TrySkipClosing(')'));
        Assert.AreEqual("()", vm.Text);
        Assert.AreEqual(2, vm.CaretIndex);
        Assert.IsFalse(vm.TrySkipClosing(')'));
        vm.UpdateCaret(1, 1, 1);
        Assert.IsTrue(vm.TryBackspacePair());
        Assert.AreEqual(string.Empty, vm.Text);
        Assert.AreEqual(0, vm.CaretIndex);
        StringAssert.Contains(vm.StatusMessage, "已删除配对");
        vm.Text = "ab";
        vm.UpdateCaret(1, 1, 1);
        Assert.IsFalse(vm.TryBackspacePair());
        vm.UpdateCaret(1, 0, 2);
        Assert.IsFalse(vm.TrySkipClosing('b'));
        Assert.IsFalse(vm.TryBackspacePair());

        vm.Text = "ab";
        vm.UpdateCaret(1, 1, 1);
        vm.TryInsertPaired('(', ')');
        Assert.AreEqual("a()b", vm.Text);
        Assert.IsTrue(vm.TrySkipClosing(')'));
        Assert.AreEqual(3, vm.CaretIndex);
        Assert.AreEqual("a()b", vm.Text);

        vm.IsReadOnly = true;
        Assert.IsFalse(vm.InsertNewLineWithAutoIndent());
        Assert.IsFalse(vm.TryBackspacePair());
        Assert.IsFalse(vm.TrySkipClosing(')'));
        Assert.IsFalse(vm.TryInsertPaired('(', ')'));
    }

    [TestMethod]
    public async Task Json_editor_auto_indents_after_colon_and_keeps_crlf()
    {
        var path = Path.Combine(_dir, "data.json");
        await File.WriteAllTextAsync(path, "{\r\n  \"a\":\r\n}\r\n");
        var vm = new FileEditorViewModel(_local,
            new FileEntry("data.json", path, 15, FileEntryKind.File, "rw-r--r--", null));
        await vm.LoadAsync();
        Assert.IsTrue(vm.IsJson);
        vm.Text = "  \"a\":";
        vm.UpdateCaret(6, 6, 6);
        Assert.IsTrue(vm.InsertNewLineWithAutoIndent());
        // The loaded file uses 2-space indentation, so the new line keeps that unit (base 2 + inner 2).
        Assert.AreEqual("  \"a\":\r\n    ", vm.Text);
        Assert.AreEqual(12, vm.CaretIndex);
        Assert.IsTrue(vm.IsDirty);
        Assert.AreEqual(string.Empty, vm.StatusMessage);
    }
}
