using Attoy.App.Services;
using Attoy.App.ViewModels;

namespace Attoy.Tests.App;

[TestClass]
public sealed class S46MarkdownTaskAndFootnoteTests
{
    [TestMethod]
    public void Markdown_parser_detects_task_list_items_checked_unchecked_and_nested()
    {
        const string markdown = """
            - [ ] todo item
            - [x] done item
              - [X] nested done
            * [ ] star todo
            1. [ ] ordered unchecked
            2. plain ordered
            - plain bullet
            """;
        var blocks = MarkdownParser.Parse(markdown);
        Assert.HasCount(7, blocks);
        var items = blocks.OfType<MarkdownListItem>().ToList();
        Assert.HasCount(7, items);
        Assert.AreEqual(new MarkdownListItem(false, 0, 0, "todo item", true, false), items[0]);
        Assert.AreEqual(new MarkdownListItem(false, 0, 0, "done item", true, true), items[1]);
        Assert.AreEqual(new MarkdownListItem(false, 0, 1, "nested done", true, true), items[2]);
        Assert.AreEqual(new MarkdownListItem(false, 0, 0, "star todo", true, false), items[3]);
        Assert.AreEqual(new MarkdownListItem(true, 1, 0, "ordered unchecked", true, false), items[4]);
        Assert.AreEqual(new MarkdownListItem(true, 2, 0, "plain ordered", false, false), items[5]);
        Assert.AreEqual(new MarkdownListItem(false, 0, 0, "plain bullet", false, false), items[6]);
        Assert.AreEqual(new MarkdownListItem(false, 0, 0, "normal"), MarkdownParser.Parse("- normal").Single());
    }

    [TestMethod]
    public void Markdown_parser_collects_footnote_definitions_and_references_without_polluting_paragraph()
    {
        const string markdown = """
            Paragraph with note[^a] and another[^b].

            [^a]: First footnote.
            [^b]: Second footnote with
                continuation line.

            Trailing paragraph.
            """;
        var blocks = MarkdownParser.Parse(markdown);
        Assert.HasCount(3, blocks);
        var paragraph = Assert.IsInstanceOfType<MarkdownParagraph>(blocks[0]);
        Assert.AreEqual("Paragraph with note[^a] and another[^b].", paragraph.Text);
        var inlines = MarkdownParser.ParseInlines(paragraph.Text);
        var refs = inlines.Where(run => run.FootnoteId is not null).ToList();
        Assert.HasCount(2, refs);
        Assert.AreEqual("a", refs[0].FootnoteId);
        Assert.AreEqual("[^a]", refs[0].Text);
        Assert.AreEqual("b", refs[1].FootnoteId);
        Assert.AreEqual("Trailing paragraph.", Assert.IsInstanceOfType<MarkdownParagraph>(blocks[1]).Text);
        var footnotes = Assert.IsInstanceOfType<MarkdownFootnotes>(blocks[2]);
        Assert.HasCount(2, footnotes.Items);
        Assert.AreEqual(new MarkdownFootnote("a", "First footnote."), footnotes.Items[0]);
        Assert.AreEqual(new MarkdownFootnote("b", "Second footnote with continuation line."), footnotes.Items[1]);

        var duplicate = MarkdownParser.Parse("[^x]: one\n\n[^x]: two");
        var group = Assert.IsInstanceOfType<MarkdownFootnotes>(duplicate.Single());
        Assert.AreEqual("one two", group.Items.Single().Text);
    }

    [TestMethod]
    public void Markdown_preview_viewmodel_counts_tasks_and_footnotes_and_updates_summary()
    {
        const string markdown = """
            - [x] done
            - [ ] todo

            Ref[^n].

            [^n]: Footnote body.
            """;
        var vm = new MarkdownPreviewViewModel("tasks.md", markdown);
        Assert.AreEqual(2, vm.TaskCount);
        Assert.AreEqual(1, vm.FootnoteCount);
        StringAssert.Contains(vm.Summary, "2 个任务");
        StringAssert.Contains(vm.Summary, "1 条脚注");

        var rendered = 0;
        vm.Rendered += () => rendered++;
        vm.UpdateMarkdown("plain text");
        Assert.AreEqual(1, rendered);
        Assert.AreEqual(0, vm.TaskCount);
        Assert.AreEqual(0, vm.FootnoteCount);
        Assert.DoesNotContain("任务", vm.Summary);
        Assert.DoesNotContain("脚注", vm.Summary);

        Assert.IsEmpty(MarkdownParser.Parse("[^orphan]: only definition").OfType<MarkdownParagraph>());
        Assert.IsNull(MarkdownParser.ParseInlines("not a [^ ref").SingleOrDefault(run => run.FootnoteId is not null));
    }
}
