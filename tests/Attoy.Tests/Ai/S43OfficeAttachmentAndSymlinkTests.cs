using System.IO.Compression;
using System.Text;
using Attoy.Ai;
using Attoy.App.Services;
using Attoy.App.ViewModels;

namespace Attoy.Tests.Ai;

[TestClass]
public sealed class S43OfficeAttachmentAndSymlinkTests
{
    private string _dir = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-s43-office-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static void WriteZip(string path, params (string Name, string Content)[] entries)
    {
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: false);
        foreach (var (name, content) in entries)
        {
            var entry = archive.CreateEntry(name);
            using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
            writer.Write(content);
        }
    }

    [TestMethod]
    public void Docx_attachment_extracts_paragraphs_tabs_breaks_and_truncates_long_text()
    {
        var path = Path.Combine(_dir, "report.docx");
        WriteZip(path,
            ("[Content_Types].xml", "<Types/>"),
            ("word/document.xml", """
                <?xml version="1.0" encoding="UTF-8"?>
                <w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main">
                  <w:body>
                    <w:p><w:r><w:t>Hello </w:t></w:r><w:r><w:t>World</w:t></w:r></w:p>
                    <w:p><w:r><w:t>A</w:t><w:tab/><w:t>B</w:t><w:br/><w:t>C</w:t></w:r></w:p>
                  </w:body>
                </w:document>
                """));
        var attachment = AiAttachmentLoader.Load(path);
        Assert.IsFalse(attachment.IsImage);
        StringAssert.Contains(attachment.MediaType, "wordprocessingml");
        Assert.AreEqual("Hello World\nA\tB\nC", attachment.Text);
        Assert.AreEqual("Office 文档", new AiAttachmentItem(attachment).KindLabel);

        var longPath = Path.Combine(_dir, "long.docx");
        var longText = new string('x', AiAttachmentLimits.MaxTextChars + 500);
        WriteZip(longPath, ("word/document.xml",
            "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body><w:p><w:r><w:t>" +
            longText + "</w:t></w:r></w:p></w:body></w:document>"));
        var longAttachment = AiAttachmentLoader.Load(longPath);
        Assert.IsNotNull(longAttachment.Text);
        Assert.IsLessThanOrEqualTo(AiAttachmentLimits.MaxTextChars + 30, longAttachment.Text!.Length);
        StringAssert.Contains(longAttachment.Text, "已截断");
    }

    [TestMethod]
    public void Xlsx_attachment_extracts_shared_strings_inline_strings_numbers_and_sheet_order()
    {
        var path = Path.Combine(_dir, "book.xlsx");
        WriteZip(path,
            ("xl/sharedStrings.xml", """
                <sst xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
                  <si><t>Name</t></si><si><t>Count</t></si><si><r><t>中</t></r><r><t>文</t></r></si>
                </sst>
                """),
            ("xl/worksheets/sheet2.xml", """
                <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
                  <sheetData><row r="1"><c r="A1" t="inlineStr"><is><t>Second</t></is></c><c r="B1" t="b"><v>1</v></c></row></sheetData>
                </worksheet>
                """),
            ("xl/worksheets/sheet1.xml", """
                <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
                  <sheetData>
                    <row r="1"><c r="A1" t="s"><v>0</v></c><c r="B1" t="s"><v>1</v></c></row>
                    <row r="2"><c r="A2" t="s"><v>2</v></c><c r="B2"><v>42</v></c><c r="C2"><v/></c></row>
                  </sheetData>
                </worksheet>
                """));
        var attachment = AiAttachmentLoader.Load(path);
        StringAssert.Contains(attachment.MediaType, "spreadsheetml");
        var lines = attachment.Text!.Split('\n');
        CollectionAssert.AreEqual(new[] { "[Sheet 1]", "Name\tCount", "中文\t42", "[Sheet 2]", "Second\tTRUE" }, lines);
    }

    [TestMethod]
    public void Pptx_attachment_extracts_slides_in_numeric_order()
    {
        var path = Path.Combine(_dir, "deck.pptx");
        WriteZip(path,
            ("ppt/slides/slide10.xml", "<p:sld xmlns:p=\"http://schemas.openxmlformats.org/presentationml/2006/main\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\"><p:cSld><p:spTree><p:sp><p:txBody><a:p><a:r><a:t>Ten</a:t></a:r></a:p></p:txBody></p:sp></p:spTree></p:cSld></p:sld>"),
            ("ppt/slides/slide2.xml", "<p:sld xmlns:p=\"http://schemas.openxmlformats.org/presentationml/2006/main\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\"><p:cSld><p:spTree><p:sp><p:txBody><a:p><a:r><a:t>Two</a:t></a:r></a:p><a:p><a:r><a:t>Line</a:t></a:r></a:p></p:txBody></p:sp></p:spTree></p:cSld></p:sld>"),
            ("ppt/slides/slide1.xml", "<p:sld xmlns:p=\"http://schemas.openxmlformats.org/presentationml/2006/main\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\"><p:cSld><p:spTree><p:sp><p:txBody><a:p><a:r><a:t>One</a:t></a:r></a:p></p:txBody></p:sp></p:spTree></p:cSld></p:sld>"));
        var attachment = AiAttachmentLoader.Load(path);
        StringAssert.Contains(attachment.MediaType, "presentationml");
        CollectionAssert.AreEqual(new[] { "[Slide 1]", "One", "[Slide 2]", "Two", "Line", "[Slide 10]", "Ten" }, attachment.Text!.Split('\n'));
    }

    [TestMethod]
    public void Office_attachment_rejects_legacy_corrupt_oversized_and_missing_content_files()
    {
        var legacy = Path.Combine(_dir, "old.doc");
        File.WriteAllText(legacy, "binary");
        var legacyError = Assert.ThrowsExactly<AiAttachmentException>(() => AiAttachmentLoader.Load(legacy));
        StringAssert.Contains(legacyError.Message, "旧版 Office");

        var corrupt = Path.Combine(_dir, "broken.docx");
        File.WriteAllText(corrupt, "not a zip");
        var corruptError = Assert.ThrowsExactly<AiAttachmentException>(() => AiAttachmentLoader.Load(corrupt));
        StringAssert.Contains(corruptError.Message, "无法解析 Office");

        var missing = Path.Combine(_dir, "empty.xlsx");
        WriteZip(missing, ("xl/workbook.xml", "<workbook/>"));
        var missingError = Assert.ThrowsExactly<AiAttachmentException>(() => AiAttachmentLoader.Load(missing));
        StringAssert.Contains(missingError.Message, "未找到工作表");

        var huge = Path.Combine(_dir, "huge.pptx");
        using (var stream = File.Create(huge)) stream.SetLength(AiAttachmentLimits.MaxOfficeBytes + 1);
        var hugeError = Assert.ThrowsExactly<AiAttachmentException>(() => AiAttachmentLoader.Load(huge));
        StringAssert.Contains(hugeError.Message, "8 MiB");
    }

    [TestMethod]
    public async Task Editor_save_through_local_symlink_updates_target_and_keeps_link_and_permissions()
    {
        if (OperatingSystem.IsWindows()) return;
        var targetPath = Path.Combine(_dir, "target.txt");
        var linkPath = Path.Combine(_dir, "link.txt");
        await File.WriteAllTextAsync(targetPath, "one\n");
        const UnixFileMode mode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        File.SetUnixFileMode(targetPath, mode);
        File.CreateSymbolicLink(linkPath, targetPath);
        var linkTargetBefore = new FileInfo(linkPath).LinkTarget;
        Assert.IsNotNull(linkTargetBefore);

        var vm = new FileEditorViewModel(new LocalFileBackend(),
            new FileEntry("link.txt", linkPath, 4, FileEntryKind.Link, "-rw-------", null));
        await vm.LoadAsync();
        Assert.IsFalse(vm.HasError, vm.ErrorMessage);
        vm.Text = "changed\n";
        await vm.SaveAsync();
        Assert.IsFalse(vm.HasError, vm.ErrorMessage);
        Assert.AreEqual("changed\n", await File.ReadAllTextAsync(targetPath));
        Assert.AreEqual("changed\n", await File.ReadAllTextAsync(linkPath));
        Assert.IsNotNull(new FileInfo(linkPath).LinkTarget);
        Assert.AreEqual(linkTargetBefore, new FileInfo(linkPath).LinkTarget);
        Assert.AreEqual(mode, File.GetUnixFileMode(targetPath));
        Assert.IsFalse(Directory.EnumerateFiles(_dir, "*.attoy-part-*").Any());
    }
}
