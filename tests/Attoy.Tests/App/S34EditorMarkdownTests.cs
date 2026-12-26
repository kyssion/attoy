using Attoy.App.Services;
using Attoy.App.ViewModels;

namespace Attoy.Tests.App;

[TestClass]
public sealed class S34EditorMarkdownTests
{
    [TestMethod]
    public void Markdown_parser_parses_headings_code_lists_quotes_rules_and_inlines()
    {
        const string markdown = """
            # Title

            Intro **bold** and *italic* with `code` and [link](https://example.com).

            - one
            - two
              - nested
            1. first
            2. second

            > quoted line
            > second line

            ```csharp
            var x = 1;
            ```

            ---
            """;
        var blocks = MarkdownParser.Parse(markdown);
        Assert.HasCount(10, blocks);
        Assert.AreEqual(new MarkdownHeading(1, "Title"), blocks[0]);
        Assert.AreEqual(new MarkdownParagraph("Intro **bold** and *italic* with `code` and [link](https://example.com)."), blocks[1]);
        Assert.AreEqual(new MarkdownListItem(false, 0, 0, "one"), blocks[2]);
        Assert.AreEqual(new MarkdownListItem(false, 0, 0, "two"), blocks[3]);
        Assert.AreEqual(new MarkdownListItem(false, 0, 1, "nested"), blocks[4]);
        Assert.AreEqual(new MarkdownListItem(true, 1, 0, "first"), blocks[5]);
        Assert.AreEqual(new MarkdownListItem(true, 2, 0, "second"), blocks[6]);
        Assert.AreEqual(new MarkdownQuote("quoted line\nsecond line"), blocks[7]);
        Assert.AreEqual(new MarkdownCodeBlock("csharp", "var x = 1;"), blocks[8]);
        Assert.IsInstanceOfType<MarkdownRule>(blocks[9]);

        var inlines = MarkdownParser.ParseInlines("Intro **bold** and *italic* with `code` and [link](https://example.com).");
        Assert.IsTrue(inlines.Any(run => run is { Text: "bold", Bold: true }));
        Assert.IsTrue(inlines.Any(run => run is { Text: "italic", Italic: true }));
        Assert.IsTrue(inlines.Any(run => run is { Text: "code", Code: true }));
        Assert.IsTrue(inlines.Any(run => run is { Text: "link", LinkUrl: "https://example.com" }));
        var combined = string.Concat(inlines.Select(run => run.Text));
        Assert.AreEqual("Intro bold and italic with code and link.", combined);

        var unclosedFence = MarkdownParser.Parse("```\nline1\nline2");
        Assert.HasCount(1, unclosedFence);
        Assert.AreEqual(new MarkdownCodeBlock(string.Empty, "line1\nline2"), unclosedFence[0]);
        Assert.IsEmpty(MarkdownParser.Parse(""));
    }

    [TestMethod]
    public void Markdown_preview_viewmodel_updates_blocks_summary_and_raises_rendered()
    {
        var vm = new MarkdownPreviewViewModel("doc.md", "# Hi\n\nBody");
        Assert.AreEqual("Markdown 预览 · doc.md", vm.Title);
        Assert.HasCount(2, vm.Blocks);
        Assert.IsTrue(vm.HasBlocks);
        StringAssert.Contains(vm.Summary, "2 个块");
        var rendered = 0;
        vm.Rendered += () => rendered++;
        vm.UpdateMarkdown("Only paragraph");
        Assert.AreEqual(1, rendered);
        Assert.HasCount(1, vm.Blocks);
        StringAssert.Contains(vm.Summary, "1 个块");
        vm.UpdateMarkdown(string.Empty);
        Assert.IsFalse(vm.HasBlocks);
        Assert.AreEqual(2, rendered);
        StringAssert.Contains(vm.Summary, "0 个块");
    }

    [TestMethod]
    public void Editor_jump_to_line_soft_wrap_and_markdown_detection_work()
    {
        var vm = new FileEditorViewModel(new LocalFileBackend(),
            new FileEntry("readme.md", "/tmp/readme.md", 0, FileEntryKind.File, "rw-r--r--", null))
        {
            Text = "a\nb\nc\nd",
        };
        Assert.IsTrue(vm.IsMarkdown);
        Assert.AreEqual(Avalonia.Media.TextWrapping.NoWrap, vm.TextWrappingMode);
        vm.WordWrap = true;
        Assert.AreEqual(Avalonia.Media.TextWrapping.Wrap, vm.TextWrappingMode);

        var carets = new List<int>();
        vm.CaretRequested += index => carets.Add(index);
        vm.JumpLineText = "3";
        vm.JumpToLineCommand.Execute(null);
        Assert.IsFalse(vm.HasError, vm.ErrorMessage);
        Assert.AreEqual(4, vm.CaretIndex);
        Assert.AreEqual(4, vm.SelectionStart);
        Assert.AreEqual(4, vm.SelectionEnd);
        Assert.HasCount(1, carets);
        Assert.AreEqual(4, carets[0]);
        StringAssert.Contains(vm.StatusMessage, "第 3 行");

        Assert.IsFalse(vm.JumpToLineNumber("0"));
        StringAssert.Contains(vm.ErrorMessage, "行号无效");
        Assert.IsFalse(vm.JumpToLineNumber("99"));
        StringAssert.Contains(vm.ErrorMessage, "行号超出范围");
        Assert.IsFalse(vm.JumpToLineNumber("abc"));
        StringAssert.Contains(vm.ErrorMessage, "行号无效");
        Assert.AreEqual(3, EditorTextOperations.CountLines("a\nb\n"));
        Assert.AreEqual(4, EditorTextOperations.GetLineStartIndex("a\nb\nc", 3));
        Assert.AreEqual(-1, EditorTextOperations.GetLineStartIndex("a", 2));
        Assert.IsFalse(new FileEditorViewModel(new LocalFileBackend(),
            new FileEntry("notes.txt", "/tmp/notes.txt", 0, FileEntryKind.File, "rw-r--r--", null)).IsMarkdown);
    }
}
