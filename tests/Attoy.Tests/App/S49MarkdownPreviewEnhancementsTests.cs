using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.App.Views;
using Avalonia.Headless;

namespace Attoy.Tests.App;

[TestClass]
public sealed class S49MarkdownPreviewEnhancementsTests
{
    [TestMethod]
    public void Markdown_parser_supports_inline_table_and_html_images_and_strips_dangerous_html()
    {
        const string markdown = """
            Paragraph with ![inline](pic.png) image.

            | Col |
            | --- |
            | ![t](table.png) |

            <div><b>safe</b> <script>alert(1)</script><img src="ok.png" onerror="bad()"><a href="javascript:alert(2)">bad</a> <a href="https://example.com">good</a><br>next</div>
            """;
        var blocks = MarkdownParser.Parse(markdown);
        Assert.HasCount(3, blocks);
        var paragraph = Assert.IsInstanceOfType<MarkdownParagraph>(blocks[0]);
        var inlineImage = MarkdownParser.ParseInlines(paragraph.Text).Single(run => run.ImageUrl is not null);
        Assert.AreEqual("inline", inlineImage.Text);
        Assert.AreEqual("pic.png", inlineImage.ImageUrl);

        var table = Assert.IsInstanceOfType<MarkdownTable>(blocks[1]);
        var cellImage = MarkdownParser.ParseInlines(table.Rows[0][0]).Single(run => run.ImageUrl is not null);
        Assert.AreEqual("t", cellImage.Text);
        Assert.AreEqual("table.png", cellImage.ImageUrl);

        var html = Assert.IsInstanceOfType<MarkdownHtmlBlock>(blocks[2]);
        var htmlText = string.Concat(html.Inlines.Select(run => run.Text));
        Assert.DoesNotContain("alert", htmlText);
        Assert.DoesNotContain("bad()", htmlText);
        Assert.DoesNotContain("onerror", htmlText);
        Assert.IsTrue(html.Inlines.Any(run => run.Text.Contains("safe") && run.Bold));
        Assert.IsTrue(html.Inlines.Any(run => run.ImageUrl == "ok.png"));
        var badLink = html.Inlines.Single(run => run.Text.Contains("bad"));
        Assert.IsNull(badLink.LinkUrl);
        var goodLink = html.Inlines.Single(run => run.Text.Contains("good"));
        Assert.AreEqual("https://example.com", goodLink.LinkUrl);
        StringAssert.Contains(htmlText, "next");
    }

    [TestMethod]
    public void Markdown_inline_html_sanitizer_preserves_safe_formatting_and_rejects_active_urls()
    {
        var runs = MarkdownParser.ParseInlines(
            "hello <b>bold</b> <a href=\"https://e.test/x\">link</a> <img src=\"i.png\" alt=\"pic\"> " +
            "<script>evil()</script> <span>kept</span> <i>it</i> &lt;tag&gt;");
        Assert.IsTrue(runs.Any(run => run.Text == "bold" && run.Bold));
        Assert.IsTrue(runs.Any(run => run.Text == "link" && run.LinkUrl == "https://e.test/x"));
        Assert.IsTrue(runs.Any(run => run.ImageUrl == "i.png" && run.Text == "pic"));
        var plain = string.Concat(runs.Select(run => run.Text));
        StringAssert.Contains(plain, "kept");
        Assert.IsTrue(runs.Any(run => run.Text == "it" && run.Italic));
        StringAssert.Contains(plain, "<tag>");
        Assert.DoesNotContain("evil", plain);
        Assert.DoesNotContain("<span>", plain);

        Assert.IsNull(MarkdownHtmlSanitizer.SanitizeLinkUrl("javascript:alert(1)"));
        Assert.IsNull(MarkdownHtmlSanitizer.SanitizeLinkUrl("java\tscript:alert(1)"));
        Assert.IsNull(MarkdownHtmlSanitizer.SanitizeLinkUrl("data:text/html,<script>"));
        Assert.IsNull(MarkdownHtmlSanitizer.SanitizeLinkUrl("vbscript:msgbox(1)"));
        Assert.AreEqual("https://example.com/x", MarkdownHtmlSanitizer.SanitizeLinkUrl("https://example.com/x"));
        Assert.AreEqual("mailto:a@example.com", MarkdownHtmlSanitizer.SanitizeLinkUrl("mailto:a@example.com"));
        Assert.IsNull(MarkdownHtmlSanitizer.SanitizeImageUrl("https://example.com/a.png"));
        Assert.IsNull(MarkdownHtmlSanitizer.SanitizeImageUrl("//cdn.example.com/a.png"));
        Assert.IsNull(MarkdownHtmlSanitizer.SanitizeImageUrl("javascript:alert(1)"));
        Assert.IsNull(MarkdownHtmlSanitizer.SanitizeImageUrl("data:image/png;base64,AAAA"));
        Assert.AreEqual("img/a.png", MarkdownHtmlSanitizer.SanitizeImageUrl("img/a.png"));
        Assert.AreEqual("../a.png", MarkdownHtmlSanitizer.SanitizeImageUrl("../a.png"));

        var escaped = MarkdownHtmlSanitizer.Parse("<p>a &lt; b &amp;&amp; c</p>");
        Assert.AreEqual("a < b && c", string.Concat(escaped.Select(run => run.Text)).Trim());
    }

    [TestMethod]
    public void Code_highlighter_tokenizes_comments_strings_keywords_numbers_and_preserves_text()
    {
        var csharp = CodeSyntaxHighlighter.HighlightLines("var x = \"hi\"; // note\nint y = 42;", "cs");
        Assert.HasCount(2, csharp);
        Assert.AreEqual("var x = \"hi\"; // note", string.Concat(csharp[0].Select(token => token.Text)));
        Assert.IsTrue(csharp[0].Any(token => token.Kind == CodeTokenKind.Keyword && token.Text == "var"));
        Assert.IsTrue(csharp[0].Any(token => token.Kind == CodeTokenKind.String && token.Text == "\"hi\""));
        Assert.IsTrue(csharp[0].Any(token => token.Kind == CodeTokenKind.Comment && token.Text == "// note"));
        Assert.AreEqual("int y = 42;", string.Concat(csharp[1].Select(token => token.Text)));
        Assert.IsTrue(csharp[1].Any(token => token.Kind == CodeTokenKind.Number && token.Text == "42"));

        var multiline = CodeSyntaxHighlighter.HighlightLines("/* start\nmiddle\nend */ let z = 1;", "js");
        Assert.HasCount(3, multiline);
        Assert.AreEqual("/* start", string.Concat(multiline[0].Select(token => token.Text)));
        Assert.AreEqual(CodeTokenKind.Comment, multiline[0].Single().Kind);
        Assert.AreEqual(CodeTokenKind.Comment, multiline[1].Single().Kind);
        Assert.IsTrue(multiline[2].Any(token => token.Kind == CodeTokenKind.Keyword && token.Text == "let"));
        Assert.IsTrue(multiline[2].Any(token => token.Kind == CodeTokenKind.Number && token.Text == "1"));

        var markup = CodeSyntaxHighlighter.HighlightLines("<tag attr=\"v\">text</tag>", "xml");
        Assert.AreEqual("<tag attr=\"v\">text</tag>", string.Concat(markup.Single().Select(token => token.Text)));
        Assert.IsTrue(markup[0].Any(token => token.Kind == CodeTokenKind.Tag && token.Text == "tag"));
        Assert.IsTrue(markup[0].Any(token => token.Kind == CodeTokenKind.Attribute && token.Text == "attr"));
        Assert.IsTrue(markup[0].Any(token => token.Kind == CodeTokenKind.String && token.Text == "\"v\""));

        var sql = CodeSyntaxHighlighter.HighlightLines("SELECT * FROM t -- note", "sql");
        Assert.AreEqual("SELECT * FROM t -- note", string.Concat(sql.Single().Select(token => token.Text)));
        Assert.IsTrue(sql[0].Any(token => token.Kind == CodeTokenKind.Keyword && token.Text == "SELECT"));
        Assert.IsTrue(sql[0].Any(token => token.Kind == CodeTokenKind.Comment && token.Text == "-- note"));

        var json = CodeSyntaxHighlighter.HighlightLines("{\"a\": 1, \"b\": true}", "json");
        Assert.IsTrue(json[0].Any(token => token.Kind == CodeTokenKind.String && token.Text == "\"a\""));
        Assert.IsTrue(json[0].Any(token => token.Kind == CodeTokenKind.Number && token.Text == "1"));
        Assert.IsTrue(json[0].Any(token => token.Kind == CodeTokenKind.Keyword && token.Text == "true"));

        var unknown = CodeSyntaxHighlighter.HighlightLines("plain text", "unknown-lang");
        Assert.AreEqual("plain text", string.Concat(unknown.Single().Select(token => token.Text)));
        Assert.AreEqual(CodeTokenKind.Plain, unknown.Single().Single().Kind);
        Assert.IsNull(CodeSyntaxHighlighter.NormalizeLanguage("unknown-lang"));
    }

    [TestMethod]
    public void Markdown_preview_search_counts_navigates_wraps_case_mode_and_updates_on_source_change()
    {
        var vm = new MarkdownPreviewViewModel("search.md", "Alpha alpha ALPHA\n\n- alpha");
        Assert.AreEqual(0, vm.SearchMatchCount);
        Assert.AreEqual(string.Empty, vm.SearchStatus);
        Assert.IsFalse(vm.HasSearchQuery);
        var changed = 0;
        vm.SearchChanged += () => changed++;

        vm.SearchQuery = "alpha";
        Assert.IsTrue(vm.HasSearchQuery);
        Assert.AreEqual(4, vm.SearchMatchCount);
        Assert.AreEqual(0, vm.CurrentMatchIndex);
        Assert.AreEqual("第 1 / 4 个匹配", vm.SearchStatus);
        Assert.AreEqual(1, changed);

        vm.NextMatchCommand.Execute(null);
        Assert.AreEqual(1, vm.CurrentMatchIndex);
        Assert.AreEqual("第 2 / 4 个匹配", vm.SearchStatus);
        vm.PreviousMatchCommand.Execute(null);
        Assert.AreEqual(0, vm.CurrentMatchIndex);
        vm.PreviousMatchCommand.Execute(null);
        Assert.AreEqual(3, vm.CurrentMatchIndex);
        vm.NextMatchCommand.Execute(null);
        Assert.AreEqual(0, vm.CurrentMatchIndex);

        vm.SearchCaseSensitive = true;
        Assert.AreEqual(2, vm.SearchMatchCount);
        Assert.AreEqual(0, vm.CurrentMatchIndex);
        Assert.AreEqual("第 1 / 2 个匹配", vm.SearchStatus);
        vm.SearchQuery = "Alpha";
        Assert.AreEqual(1, vm.SearchMatchCount);
        Assert.AreEqual("第 1 / 1 个匹配", vm.SearchStatus);

        vm.SearchQuery = "not-found";
        Assert.AreEqual(0, vm.SearchMatchCount);
        Assert.AreEqual(-1, vm.CurrentMatchIndex);
        Assert.AreEqual("没有匹配", vm.SearchStatus);
        vm.NextMatchCommand.Execute(null);
        Assert.AreEqual(-1, vm.CurrentMatchIndex);

        vm.SearchCaseSensitive = false;
        vm.SearchQuery = "alpha";
        Assert.AreEqual(4, vm.SearchMatchCount);
        vm.UpdateMarkdown("alpha");
        Assert.AreEqual(1, vm.SearchMatchCount);
        Assert.AreEqual(0, vm.CurrentMatchIndex);
        Assert.AreEqual("第 1 / 1 个匹配", vm.SearchStatus);
        vm.SearchQuery = string.Empty;
        Assert.IsFalse(vm.HasSearchQuery);
        Assert.AreEqual(string.Empty, vm.SearchStatus);
    }

    [TestMethod]
    [DoNotParallelize]
    public void Markdown_preview_window_renders_search_highlight_inline_image_and_code_highlight()
    {
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
        using var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessTestAppBuilder));
        session.Dispatch(() =>
        {
            const string markdown = """
                # Title

                Paragraph with ![inline](pic.png) and **alpha** alpha.

                ```cs
                var x = 1; // alpha
                ```

                | A |
                | --- |
                | ![t](t.png) |
                """;
            var calls = 0;
            var vm = new MarkdownPreviewViewModel("doc.md", markdown, (url, _) =>
            {
                calls++;
                Assert.IsTrue(url is "pic.png" or "t.png");
                return Task.FromResult(new ImagePreviewData(png, new ImageInfo("PNG", 1, 1, png.Length)));
            });
            var window = new MarkdownPreviewWindow { DataContext = vm };
            window.Show();
            try
            {
                vm.SearchQuery = "alpha";
                Assert.AreEqual(2, vm.SearchMatchCount);
                vm.NextMatchCommand.Execute(null);
                var frame = window.CaptureRenderedFrame();
                Assert.IsNotNull(frame);
                Assert.IsGreaterThan(0, frame.PixelSize.Width);
                Assert.IsGreaterThan(0, frame.PixelSize.Height);
                Assert.AreEqual(2, calls);
                vm.UpdateMarkdown("plain alpha");
                Assert.AreEqual(1, vm.SearchMatchCount);
                vm.SearchQuery = string.Empty;
                Assert.AreEqual(0, vm.SearchMatchCount);
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);
    }

    [TestMethod]
    public void Markdown_preview_counts_inline_and_table_images_and_builds_plain_text_for_copy()
    {
        const string markdown = """
            # Title

            Paragraph with ![inline](pic.png).

            ![block](b.png "Cap")

            | H |
            | --- |
            | ![cell](c.png) |

            ```cs
            var x = 1;
            ```

            <strong>html</strong> <img src="h.png" alt="H">

            Foot[^a].

            [^a]: note
            """;
        var vm = new MarkdownPreviewViewModel("copy.md", markdown);
        Assert.AreEqual(4, vm.ImageCount);
        StringAssert.Contains(vm.Summary, "4 张图片");
        StringAssert.Contains(vm.Summary, "1 个表格");
        StringAssert.Contains(vm.Summary, "1 条脚注");
        var plain = vm.BuildPlainText();
        StringAssert.Contains(plain, "Title");
        StringAssert.Contains(plain, "Paragraph with inline.");
        StringAssert.Contains(plain, "block — Cap");
        StringAssert.Contains(plain, "H\ncell");
        StringAssert.Contains(plain, "var x = 1;");
        StringAssert.Contains(plain, "html");
        StringAssert.Contains(plain, "[^a] note");

        var segments = MarkdownBlockText.GetSearchSegments(vm.Blocks);
        Assert.IsTrue(segments.Any(segment => segment.Contains("Paragraph with")));
        Assert.IsTrue(segments.Any(segment => segment.Contains("block — Cap")));
        Assert.IsTrue(segments.Any(segment => segment == "var x = 1;" || segment.Contains("var")));
    }
}
