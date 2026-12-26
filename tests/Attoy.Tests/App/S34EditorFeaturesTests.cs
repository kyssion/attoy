using System.Text;
using Attoy.App.Services;
using Attoy.App.ViewModels;

namespace Attoy.Tests.App;

[TestClass]
public sealed class S34EditorFeaturesTests
{
    private string _dir = null!;
    private LocalFileBackend _local = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-editor-features-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _local = new LocalFileBackend();
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public void Codec_supports_15_encodings_manual_decode_roundtrip_and_rejects_lossy_save()
    {
        Assert.HasCount(15, TextFileCodec.EncodingChoices);
        Assert.HasCount(15, TextFileCodec.EncodingNames);
        foreach (var name in new[]
                 {
                     "UTF-8", "UTF-8 (BOM)", "UTF-16 LE", "UTF-16 BE", "UTF-32 LE", "UTF-32 BE",
                     "GB18030", "GBK", "Big5", "Shift_JIS", "EUC-JP", "EUC-KR",
                     "ISO-8859-1", "Windows-1252", "KOI8-R",
                 })
        {
            Assert.Contains(name, TextFileCodec.EncodingNames.ToList());
        }
        foreach (var choice in TextFileCodec.EncodingChoices)
        {
            var sample = choice.Name switch
            {
                "GB18030" or "GBK" => "中文内容",
                "Big5" => "繁體內容",
                "Shift_JIS" or "EUC-JP" => "日本語テスト",
                "EUC-KR" => "한국어",
                "KOI8-R" => "Привет",
                "ISO-8859-1" or "Windows-1252" => "café",
                _ => "hello 世界\nline2",
            };
            var bytes = TextFileCodec.EncodeAs(sample, choice.Name);
            var (detected, text) = TextFileCodec.DecodeAs(bytes, choice.Name);
            Assert.AreEqual(sample, text, choice.Name);
            Assert.AreEqual(choice.Name, detected.EncodingName);
            Assert.AreEqual(choice.EmitBom, detected.HasBom, choice.Name);
            var roundtrip = TextFileCodec.EncodeAs(text, choice.Name);
            CollectionAssert.AreEqual(bytes, roundtrip, choice.Name);
        }

        var bomBytes = TextFileCodec.EncodeAs("a\r\nb\r\n", "UTF-8 (BOM)");
        Assert.AreEqual(0xEF, bomBytes[0]);
        Assert.AreEqual(0xBB, bomBytes[1]);
        Assert.AreEqual(0xBF, bomBytes[2]);
        var (bomDetected, bomText) = TextFileCodec.DecodeAs(bomBytes, "UTF-8 (BOM)");
        Assert.AreEqual("a\r\nb\r\n", bomText);
        Assert.AreEqual("\r\n", bomDetected.NewLine);

        var winBytes = TextFileCodec.EncodeAs("café", "Windows-1252");
        var (winDetected, _) = TextFileCodec.DecodeAs(winBytes, "Windows-1252");
        var lossy = Assert.ThrowsExactly<EncoderFallbackException>(() =>
            TextFileCodec.EncodeText("中文", winDetected, "\n"));
        StringAssert.Contains(lossy.Message, "Windows-1252");
    }

    [TestMethod]
    public async Task Editor_encoding_selection_redecodes_and_save_rejects_lossy_encoding()
    {
        var sjisPath = Path.Combine(_dir, "japanese.txt");
        var sjisBytes = TextFileCodec.EncodeAs("日本語テスト", "Shift_JIS");
        await File.WriteAllBytesAsync(sjisPath, sjisBytes);
        var sjisEntry = new FileEntry("japanese.txt", sjisPath, sjisBytes.Length, FileEntryKind.File, "rw-r--r--", null);
        var vm = new FileEditorViewModel(_local, sjisEntry);
        await vm.LoadAsync();
        Assert.IsFalse(vm.HasError, vm.ErrorMessage);
        vm.SelectedEncoding = "Shift_JIS";
        Assert.IsFalse(vm.HasError, vm.ErrorMessage);
        Assert.AreEqual("Shift_JIS", vm.EncodingName);
        Assert.AreEqual("日本語テスト", vm.Text);
        Assert.IsFalse(vm.IsDirty);
        StringAssert.Contains(vm.StatusMessage, "重新解码");
        await vm.SaveAsync();
        Assert.IsFalse(vm.HasError, vm.ErrorMessage);
        Assert.AreEqual("日本語テスト", TextFileCodec.DecodeAs(await File.ReadAllBytesAsync(sjisPath), "Shift_JIS").Text);

        var winPath = Path.Combine(_dir, "latin.txt");
        await File.WriteAllBytesAsync(winPath, TextFileCodec.EncodeAs("café", "Windows-1252"));
        var winVm = new FileEditorViewModel(_local, new FileEntry("latin.txt", winPath, 4, FileEntryKind.File, "rw-r--r--", null));
        await winVm.LoadAsync();
        winVm.SelectedEncoding = "Windows-1252";
        Assert.AreEqual("café", winVm.Text);
        var before = await File.ReadAllBytesAsync(winPath);
        winVm.Text = "中文";
        await winVm.SaveAsync();
        Assert.IsTrue(winVm.HasError);
        StringAssert.Contains(winVm.ErrorMessage, "无法表示");
        CollectionAssert.AreEqual(before, await File.ReadAllBytesAsync(winPath));
    }

    [TestMethod]
    public async Task Editor_find_replace_supports_case_whole_word_regex_and_selection_events()
    {
        var path = Path.Combine(_dir, "find.txt");
        await File.WriteAllTextAsync(path, "Foo foo food\nbar foo\n");
        var vm = new FileEditorViewModel(_local, new FileEntry("find.txt", path, 21, FileEntryKind.File, "rw-r--r--", null));
        await vm.LoadAsync();
        vm.FindText = "foo";
        Assert.HasCount(4, vm.FindAllMatches());
        vm.WholeWord = true;
        Assert.HasCount(3, vm.FindAllMatches());
        vm.CaseSensitive = true;
        var matches = vm.FindAllMatches();
        Assert.HasCount(2, matches);
        Assert.AreEqual(4, matches[0].Index);
        Assert.AreEqual(17, matches[1].Index);

        var selections = new List<(int Start, int Length)>();
        vm.SelectRequested += (start, length) => selections.Add((start, length));
        Assert.IsTrue(vm.FindNextMatch());
        Assert.IsTrue(vm.FindNextMatch());
        Assert.IsTrue(vm.FindNextMatch());
        Assert.HasCount(3, selections);
        Assert.AreEqual((4, 3), selections[0]);
        Assert.AreEqual((17, 3), selections[1]);
        Assert.AreEqual((4, 3), selections[2]);
        StringAssert.Contains(vm.StatusMessage, "匹配 1/2");

        vm.CaseSensitive = false;
        vm.WholeWord = false;
        vm.FindText = @"f(o+)";
        vm.UseRegex = true;
        vm.ReplaceText = "F$1";
        Assert.AreEqual(4, vm.ReplaceAllMatches());
        Assert.AreEqual("Foo Foo Food\nbar Foo\n", vm.Text);
        StringAssert.Contains(vm.StatusMessage, "已替换 4 处");

        vm.Text = "Foo foo food\nbar foo\n";
        vm.UseRegex = false;
        vm.WholeWord = true;
        vm.FindText = "foo";
        vm.ReplaceText = "baz";
        Assert.AreEqual(3, vm.ReplaceAllMatches());
        Assert.AreEqual("baz baz food\nbar baz\n", vm.Text);
        Assert.IsTrue(vm.IsDirty);

        vm.Text = "unchanged";
        vm.UseRegex = true;
        vm.FindText = "(abc";
        Assert.AreEqual(0, vm.ReplaceAllMatches());
        Assert.IsTrue(vm.HasError);
        StringAssert.Contains(vm.ErrorMessage, "查找表达式无效");
        Assert.AreEqual("unchanged", vm.Text);
    }

    [TestMethod]
    public async Task Editor_line_operations_duplicate_delete_move_and_comment_toggle()
    {
        var path = Path.Combine(_dir, "sample.cs");
        await File.WriteAllTextAsync(path, "one\ntwo\nthree\n");
        var vm = new FileEditorViewModel(_local, new FileEntry("sample.cs", path, 14, FileEntryKind.File, "rw-r--r--", null));
        await vm.LoadAsync();
        Assert.AreEqual("//", vm.CommentPrefix);
        vm.UpdateCaret(4, 4, 4);
        vm.DuplicateLineCommand.Execute(null);
        Assert.AreEqual("one\ntwo\ntwo\nthree\n", vm.Text);
        Assert.AreEqual(8, vm.CaretIndex);
        StringAssert.Contains(vm.StatusMessage, "已复制当前行");

        vm.DeleteLineCommand.Execute(null);
        Assert.AreEqual("one\ntwo\nthree\n", vm.Text);

        vm.Text = "a\nb\nc";
        vm.UpdateCaret(2, 2, 2);
        vm.MoveLineUpCommand.Execute(null);
        Assert.AreEqual("b\na\nc", vm.Text);
        Assert.AreEqual(0, vm.CaretIndex);
        vm.MoveLineDownCommand.Execute(null);
        Assert.AreEqual("a\nb\nc", vm.Text);
        Assert.AreEqual(2, vm.CaretIndex);

        vm.Text = "a\n  b\n\n";
        vm.UpdateCaret(0, 0, vm.Text.Length);
        vm.ToggleCommentCommand.Execute(null);
        Assert.AreEqual("// a\n  // b\n\n", vm.Text);
        vm.UpdateCaret(0, 0, vm.Text.Length);
        vm.ToggleCommentCommand.Execute(null);
        Assert.AreEqual("a\n  b\n\n", vm.Text);

        var duplicate = EditorTextOperations.DuplicateLine("a\r\nb\r\n", 0);
        Assert.AreEqual("a\r\na\r\nb\r\n", duplicate.Text);
        var commented = EditorTextOperations.ToggleComment("a\r\nb\r\n", 0, "a\r\nb\r\n".Length, "#");
        Assert.AreEqual("# a\r\n# b\r\n", commented.Text);
        var moved = EditorTextOperations.MoveLine("a\r\nb\r\n", 3, -1);
        Assert.AreEqual("b\r\na\r\n", moved.Text);
    }
}
