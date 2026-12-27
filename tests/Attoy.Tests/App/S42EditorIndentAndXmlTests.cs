using Attoy.App.Services;
using Attoy.App.ViewModels;

namespace Attoy.Tests.App;

[TestClass]
public sealed class S42EditorIndentAndXmlTests
{
    private string _dir = null!;
    private LocalFileBackend _local = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-s42-editor-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _local = new LocalFileBackend();
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public void Detect_indent_unit_prefers_file_tabs_or_spaces_and_defaults_to_four_spaces()
    {
        Assert.AreEqual("    ", EditorTextOperations.DetectIndentUnit(string.Empty));
        Assert.AreEqual("    ", EditorTextOperations.DetectIndentUnit("a\nb\n"));
        Assert.AreEqual("    ", EditorTextOperations.DetectIndentUnit("    a\n        b\n"));
        Assert.AreEqual("  ", EditorTextOperations.DetectIndentUnit("a\n  b\n    c\n"));
        Assert.AreEqual("\t", EditorTextOperations.DetectIndentUnit("a\n\tb\n\t\tc\n"));
        Assert.AreEqual("\t", EditorTextOperations.DetectIndentUnit("a\n\tb\n  c\n\td\n"));
        Assert.AreEqual("    ", EditorTextOperations.DetectIndentUnit("a\n  b\n    c\n    d\n"));
        Assert.AreEqual("        ", EditorTextOperations.DetectIndentUnit("a\n            b\n"));
    }

    [TestMethod]
    public async Task Editor_load_detects_indent_style_and_uses_it_for_tab_and_newline_auto_indent()
    {
        var tabPath = Path.Combine(_dir, "tabs.cs");
        await File.WriteAllTextAsync(tabPath, "class A\n{\n\tvoid M()\n\t{\n\t}\n}\n");
        var tabVm = new FileEditorViewModel(_local, new FileEntry("tabs.cs", tabPath, 0, FileEntryKind.File, "rw-r--r--", null));
        await tabVm.LoadAsync();
        Assert.AreEqual("\t", tabVm.IndentUnit);
        Assert.AreEqual("Tab", tabVm.IndentStyleLabel);
        tabVm.Text = "if (x) {";
        tabVm.UpdateCaret(8, 8, 8);
        Assert.IsTrue(tabVm.InsertNewLineWithAutoIndent());
        Assert.AreEqual("if (x) {\n\t", tabVm.Text);
        tabVm.Text = "a\nb";
        tabVm.UpdateCaret(0, 0, 3);
        tabVm.IndentSelection();
        Assert.AreEqual("\ta\n\tb", tabVm.Text);
        tabVm.UpdateCaret(0, 0, 5);
        tabVm.OutdentSelection();
        Assert.AreEqual("a\nb", tabVm.Text);

        var spacePath = Path.Combine(_dir, "spaces.txt");
        await File.WriteAllTextAsync(spacePath, "root\n  child\n    grand\n");
        var spaceVm = new FileEditorViewModel(_local, new FileEntry("spaces.txt", spacePath, 0, FileEntryKind.File, "rw-r--r--", null));
        await spaceVm.LoadAsync();
        Assert.AreEqual("  ", spaceVm.IndentUnit);
        Assert.AreEqual("2 空格", spaceVm.IndentStyleLabel);
        spaceVm.Text = "{\n}";
        spaceVm.UpdateCaret(1, 1, 1);
        Assert.IsTrue(spaceVm.InsertNewLineWithAutoIndent());
        Assert.AreEqual("{\n  \n}", spaceVm.Text);
        spaceVm.Text = "x";
        spaceVm.UpdateCaret(0, 0, 0);
        spaceVm.IndentSelection();
        Assert.AreEqual("  x", spaceVm.Text);
    }

    [TestMethod]
    public void Xml_formatter_matches_preserving_cases_and_is_idempotent()
    {
        var cases = new (string Source, string Want)[]
        {
            ("<?xml version=\"1.0\"?><r xmlns:x=\"urn:x\"><!-- hi --><x:a n='1'/><b>a &amp; b</b></r>",
                "<?xml version=\"1.0\"?>\n<r xmlns:x=\"urn:x\">\n  <!-- hi -->\n  <x:a n='1'/>\n  <b>a &amp; b</b>\n</r>\n"),
            ("<r><one/>\n\n<two/></r>", "<r>\n  <one/>\n\n  <two/>\n</r>\n"),
            ("<r>\n <p><b>one</b> two</p><n>  </n></r>", "<r>\n  <p><b>one</b> two</p>\n  <n>  </n>\n</r>\n"),
            ("<r><a xml:space=\"preserve\"> <b/>  <c/> </a><d><![CDATA[ <x/> ]]></d></r>",
                "<r>\n  <a xml:space=\"preserve\"> <b/>  <c/> </a>\n  <d><![CDATA[ <x/> ]]></d>\n</r>\n"),
        };
        foreach (var (source, want) in cases)
        {
            Assert.IsTrue(EditorTextOperations.TryFormatXml(source, out var got, out var error), error);
            Assert.AreEqual(want, got);
            Assert.IsTrue(EditorTextOperations.TryFormatXml(got, out var again, out var error2), error2);
            Assert.AreEqual(got, again);
        }
    }

    [TestMethod]
    public void Xml_formatter_preserves_newline_style_and_non_utf8_declaration_spelling()
    {
        const string source = "<?xml version=\"1.0\" encoding=\"ISO-8859-1\"?><root><item>café 中文</item></root>";
        Assert.IsTrue(EditorTextOperations.TryFormatXml(source, out var formatted, out var error), error);
        Assert.AreEqual("<?xml version=\"1.0\" encoding=\"ISO-8859-1\"?>\n<root>\n  <item>café 中文</item>\n</root>\n", formatted);

        Assert.IsTrue(EditorTextOperations.TryFormatXml("<r><a/></r>", out var lf, out var err), err);
        Assert.IsTrue(EditorTextOperations.TryFormatXml("<r>\r\n<a/>\r\n</r>", out var crlf, out err), err);
        Assert.AreEqual("<r>\r\n  <a/>\r\n</r>\r\n", crlf);
        Assert.AreEqual("<r>\n  <a/>\n</r>\n", lf);
    }

    [TestMethod]
    public void Xml_formatter_reports_invalid_documents_without_changing_input()
    {
        foreach (var invalid in new[] { "<r>\n<x></r>", "<a/><b/>", "text<r/>", "<r/>tail", "<!-- missing root -->", "<r><!-- unclosed</r>" })
        {
            Assert.IsFalse(EditorTextOperations.TryFormatXml(invalid, out var formatted, out var error), invalid);
            Assert.AreEqual(invalid, formatted, invalid);
            StringAssert.Contains(error, "XML 解析失败", invalid);
        }
        Assert.IsFalse(EditorTextOperations.TryFormatXml("  ", out _, out var emptyError));
        StringAssert.Contains(emptyError, "XML 内容为空");
    }

    [TestMethod]
    public void Editor_format_command_supports_xml_with_readonly_and_invalid_guards()
    {
        var xml = new FileEditorViewModel(_local,
            new FileEntry("config.xml", "/tmp/config.xml", 0, FileEntryKind.File, "rw-r--r--", null))
        {
            Text = "<root><item id='1'>value</item></root>",
        };
        Assert.IsTrue(xml.IsXml);
        Assert.IsTrue(xml.IsFormattable);
        xml.FormatDocumentCommand.Execute(null);
        Assert.IsFalse(xml.HasError, xml.ErrorMessage);
        Assert.AreEqual("<root>\n  <item id='1'>value</item>\n</root>\n", xml.Text);
        StringAssert.Contains(xml.StatusMessage, "XML");
        Assert.IsTrue(xml.IsDirty);

        xml.Text = "<root><broken></root>";
        xml.FormatDocumentCommand.Execute(null);
        Assert.IsTrue(xml.HasError);
        StringAssert.Contains(xml.ErrorMessage, "XML 解析失败");
        Assert.AreEqual("<root><broken></root>", xml.Text);

        var readOnly = new FileEditorViewModel(_local,
            new FileEntry("read.xml", "/tmp/read.xml", 0, FileEntryKind.File, "r--r--r--", null))
        {
            Text = "<r><a/></r>",
            IsReadOnly = true,
        };
        readOnly.FormatDocumentCommand.Execute(null);
        Assert.IsTrue(readOnly.HasError);
        StringAssert.Contains(readOnly.ErrorMessage, "只读");
        Assert.AreEqual("<r><a/></r>", readOnly.Text);
    }
}
