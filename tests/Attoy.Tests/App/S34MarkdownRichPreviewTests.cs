using Attoy.App.Services;
using Attoy.App.ViewModels;

namespace Attoy.Tests.App;

[TestClass]
public sealed class S34MarkdownRichPreviewTests
{
    private string _dir = null!;
    private LocalFileBackend _local = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-markdown-rich-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _local = new LocalFileBackend();
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public void Markdown_parser_supports_pipe_tables_images_and_inline_image_runs()
    {
        const string markdown = """
            | Name | Count | Note |
            | :--- | ---: | :---: |
            | **a** | 12 | `x` |
            | a \| b | 3 | |
            | c | 4 | extra | ignored |

            Paragraph with ![inline](pic.png) and [link](https://example.com).

            ![alt text](images/photo.png "Photo title")

            ![](images/empty.png)
            """;
        var blocks = MarkdownParser.Parse(markdown);
        Assert.HasCount(4, blocks);
        var table = Assert.IsInstanceOfType<MarkdownTable>(blocks[0]);
        CollectionAssert.AreEqual(new[] { "Name", "Count", "Note" }, table.Headers.ToList());
        CollectionAssert.AreEqual(
            new[] { MarkdownTableAlignment.Left, MarkdownTableAlignment.Right, MarkdownTableAlignment.Center },
            table.Alignments.ToList());
        Assert.HasCount(3, table.Rows);
        Assert.AreEqual("**a**", table.Rows[0][0]);
        Assert.AreEqual("12", table.Rows[0][1]);
        Assert.AreEqual("`x`", table.Rows[0][2]);
        Assert.AreEqual("a | b", table.Rows[1][0]);
        Assert.AreEqual("3", table.Rows[1][1]);
        Assert.AreEqual(string.Empty, table.Rows[1][2]);
        Assert.AreEqual("c", table.Rows[2][0]);
        Assert.AreEqual("extra", table.Rows[2][2]);

        var paragraph = Assert.IsInstanceOfType<MarkdownParagraph>(blocks[1]);
        Assert.AreEqual("Paragraph with ![inline](pic.png) and [link](https://example.com).", paragraph.Text);
        var inlines = MarkdownParser.ParseInlines(paragraph.Text);
        var imageRun = inlines.Single(run => run.ImageUrl is not null);
        Assert.AreEqual("inline", imageRun.Text);
        Assert.AreEqual("pic.png", imageRun.ImageUrl);
        Assert.IsTrue(inlines.Any(run => run is { Text: "link", LinkUrl: "https://example.com" }));

        Assert.AreEqual(new MarkdownImage("alt text", "images/photo.png", "Photo title"), blocks[2]);
        Assert.AreEqual(new MarkdownImage(string.Empty, "images/empty.png"), blocks[3]);
        Assert.AreEqual("Title", MarkdownParser.Parse("![a](pic.png 'Title')")[0] is MarkdownImage image ? image.Title : null);

        var notTable = MarkdownParser.Parse("a | b\n--- | not-a-separator");
        Assert.HasCount(1, notTable);
        Assert.IsInstanceOfType<MarkdownParagraph>(notTable[0]);
        var single = Assert.IsInstanceOfType<MarkdownTable>(MarkdownParser.Parse("| single |\n| --- |").Single());
        CollectionAssert.AreEqual(new[] { "single" }, single.Headers.ToList());
        Assert.IsEmpty(single.Rows);
    }

    [TestMethod]
    public async Task Markdown_image_resolver_loads_relative_encoded_absolute_and_rejects_remote_or_invalid()
    {
        var docsDir = Path.Combine(_dir, "docs");
        var assetsDir = Path.Combine(_dir, "assets");
        Directory.CreateDirectory(docsDir);
        Directory.CreateDirectory(assetsDir);
        var imagePath = Path.Combine(assetsDir, "my pic.png");
        await File.WriteAllBytesAsync(imagePath, CreateMinimalPng());
        await File.WriteAllTextAsync(Path.Combine(assetsDir, "not-image.txt"), "plain text");
        var documentPath = Path.Combine(docsDir, "doc.md");
        await File.WriteAllTextAsync(documentPath, "# doc\n");
        var vm = new FileEditorViewModel(_local,
            new FileEntry("doc.md", documentPath, 7, FileEntryKind.File, "rw-r--r--", null));

        Assert.AreEqual(imagePath, vm.ResolveMarkdownResourcePath("../assets/my%20pic.png?raw=1#top"));
        Assert.AreEqual(imagePath, vm.ResolveMarkdownResourcePath(imagePath));
        Assert.ThrowsExactly<NotSupportedException>(() => vm.ResolveMarkdownResourcePath("https://example.com/a.png"));
        Assert.ThrowsExactly<NotSupportedException>(() => vm.ResolveMarkdownResourcePath("data:image/png;base64,AAAA"));
        Assert.ThrowsExactly<ArgumentException>(() => vm.ResolveMarkdownResourcePath(" "));
        Assert.ThrowsExactly<ArgumentException>(() => vm.ResolveMarkdownResourcePath("?raw=1"));

        var data = await vm.LoadMarkdownImageAsync("../assets/my%20pic.png");
        Assert.AreEqual("PNG", data.Info.Format);
        Assert.AreEqual(1, data.Info.Width);
        Assert.AreEqual(1, data.Info.Height);
        CollectionAssert.AreEqual(CreateMinimalPng(), data.Bytes);

        var invalid = await ThrowsAsync<InvalidDataException>(() => vm.LoadMarkdownImageAsync("../assets/not-image.txt"));
        StringAssert.Contains(invalid.Message, "不支持的图片格式");
        var missing = await ThrowsAsync<IOException>(() => vm.LoadMarkdownImageAsync("../assets/missing.png"));
        Assert.IsNotEmpty(missing.Message);
    }

    [TestMethod]
    public async Task Markdown_preview_viewmodel_counts_resources_caches_images_and_clears_on_update()
    {
        const string markdown = """
            ![pic](pic.png)

            | A | B |
            | --- | --- |
            | 1 | 2 |
            """;
        var imageData = new ImagePreviewData(CreateMinimalPng(), new ImageInfo("PNG", 1, 1, 24));
        var calls = 0;
        var vm = new MarkdownPreviewViewModel("doc.md", markdown, (url, _) =>
        {
            calls++;
            Assert.AreEqual("pic.png", url);
            return Task.FromResult(imageData);
        });
        Assert.IsTrue(vm.HasImageLoader);
        Assert.AreEqual(1, vm.ImageCount);
        Assert.AreEqual(1, vm.TableCount);
        StringAssert.Contains(vm.Summary, "1 张图片");
        StringAssert.Contains(vm.Summary, "1 个表格");
        Assert.AreSame(imageData, await vm.LoadImageAsync("pic.png"));
        Assert.AreSame(imageData, await vm.LoadImageAsync("pic.png"));
        Assert.AreEqual(1, calls);
        await ThrowsAsync<ArgumentException>(() => vm.LoadImageAsync(" "));

        var noLoader = new MarkdownPreviewViewModel("doc.md", markdown);
        Assert.IsFalse(noLoader.HasImageLoader);
        Assert.IsNull(await noLoader.LoadImageAsync("pic.png"));
        Assert.AreEqual(1, noLoader.ImageCount);

        vm.UpdateMarkdown("plain text");
        Assert.AreEqual(0, vm.ImageCount);
        Assert.AreEqual(0, vm.TableCount);
        Assert.DoesNotContain("张图片", vm.Summary);
        Assert.DoesNotContain("个表格", vm.Summary);
        vm.UpdateMarkdown(markdown);
        Assert.AreSame(imageData, await vm.LoadImageAsync("pic.png"));
        Assert.AreEqual(2, calls);
    }

    [TestMethod]
    public void Markdown_scroll_sync_maps_offsets_proportionally_and_handles_empty_ranges()
    {
        Assert.AreEqual(0, MarkdownScrollSync.MapOffset(0, 100, 20, 400, 100));
        Assert.AreEqual(150, MarkdownScrollSync.MapOffset(40, 100, 20, 400, 100), 0.001);
        Assert.AreEqual(300, MarkdownScrollSync.MapOffset(999, 100, 20, 400, 100), 0.001);
        Assert.AreEqual(0, MarkdownScrollSync.MapOffset(50, 100, 200, 400, 100));
        Assert.AreEqual(0, MarkdownScrollSync.MapOffset(50, 100, 20, 100, 200));
        Assert.AreEqual(0, MarkdownScrollSync.MapOffset(50, 150, 100, 100, 150));
        Assert.AreEqual(25, MarkdownScrollSync.MapOffset(25, 150, 100, 200, 150), 0.001);
    }

    private static byte[] CreateMinimalPng()
    {
        var bytes = new byte[24];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }.CopyTo(bytes, 0);
        bytes[16] = 0; bytes[17] = 0; bytes[18] = 0; bytes[19] = 1;
        bytes[20] = 0; bytes[21] = 0; bytes[22] = 0; bytes[23] = 1;
        return bytes;
    }

    private static async Task<TException> ThrowsAsync<TException>(Func<Task> action) where TException : Exception
    {
        try
        {
            await action();
        }
        catch (TException ex)
        {
            return ex;
        }
        catch (Exception ex)
        {
            Assert.Fail($"Expected {typeof(TException).Name} but got {ex.GetType().Name}: {ex.Message}");
        }
        Assert.Fail($"Expected {typeof(TException).Name} but no exception was thrown.");
        throw new InvalidOperationException();
    }
}
