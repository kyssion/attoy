using Attoy.App.Services;
using Attoy.App.ViewModels;

namespace Attoy.Tests.App;

[TestClass]
public sealed class S34DragAndFormatTests
{
    private string _dir = null!;
    private LocalFileBackend _local = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-drag-format-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _local = new LocalFileBackend();
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public void Editor_formatter_reindents_braces_ignoring_strings_comments_and_preserves_newlines()
    {
        const string input = "class A\n{\n// {\nstring s = \"}\";\nvoid M()\n{\nif (x) {\nreturn;\n} else {\nwork();\n}\n}\n}\n";
        const string expected = "class A\n{\n    // {\n    string s = \"}\";\n    void M()\n    {\n        if (x) {\n            return;\n        } else {\n            work();\n        }\n    }\n}\n";
        Assert.AreEqual(expected, EditorTextOperations.FormatIndentation(input, 4));
        Assert.AreEqual("if (x) {\r\n  foo();\r\n}\r\n", EditorTextOperations.FormatIndentation("if (x) {\r\nfoo();\r\n}\r\n", 2));
        Assert.AreEqual("if (x) {\n\n  foo();\n}\n", EditorTextOperations.FormatIndentation("if (x) {\n\nfoo();\n}\n", 2));
        Assert.AreEqual("/* {\n}\n*/\nif (x) {\n  y();\n}\n",
            EditorTextOperations.FormatIndentation("/* {\n}\n*/\nif (x) {\ny();\n}\n", 2));
        Assert.AreEqual("if (a) {\n  while (b) {\n    x();\n}}\ny();\n",
            EditorTextOperations.FormatIndentation("if (a) {\nwhile (b) {\nx();\n}}\ny();\n", 2));
        Assert.AreEqual("hello\nworld", EditorTextOperations.FormatIndentation("  hello  \n  world"));
        Assert.AreEqual(string.Empty, EditorTextOperations.FormatIndentation(string.Empty));
        Assert.AreEqual("\n", EditorTextOperations.FormatIndentation("\n"));
    }

    [TestMethod]
    public void Editor_format_command_formats_brace_languages_and_json_with_guards()
    {
        var cs = new FileEditorViewModel(_local,
            new FileEntry("Program.cs", "/tmp/Program.cs", 0, FileEntryKind.File, "rw-r--r--", null))
        {
            Text = "class A\n{\nvoid M(){\nint x=1;\n}\n}\n",
        };
        Assert.IsTrue(cs.IsBraceFormattable);
        Assert.IsTrue(cs.IsFormattable);
        Assert.IsFalse(cs.IsJson);
        cs.FormatDocumentCommand.Execute(null);
        Assert.IsFalse(cs.HasError, cs.ErrorMessage);
        Assert.AreEqual("class A\n{\n    void M(){\n        int x=1;\n    }\n}\n", cs.Text);
        Assert.IsTrue(cs.IsDirty);
        StringAssert.Contains(cs.StatusMessage, "花括号");
        cs.FormatDocumentCommand.Execute(null);
        StringAssert.Contains(cs.StatusMessage, "已符合");

        var json = new FileEditorViewModel(_local,
            new FileEntry("data.json", "/tmp/data.json", 0, FileEntryKind.File, "rw-r--r--", null))
        {
            Text = "{\"a\":1}",
        };
        json.FormatDocumentCommand.Execute(null);
        Assert.IsFalse(json.HasError, json.ErrorMessage);
        StringAssert.Contains(json.Text, "\"a\": 1");
        StringAssert.Contains(json.StatusMessage, "JSON");

        var text = new FileEditorViewModel(_local,
            new FileEntry("note.txt", "/tmp/note.txt", 0, FileEntryKind.File, "rw-r--r--", null))
        {
            Text = "hello",
        };
        Assert.IsFalse(text.IsFormattable);
        text.FormatDocumentCommand.Execute(null);
        Assert.IsTrue(text.HasError);
        StringAssert.Contains(text.ErrorMessage, "不支持格式化");

        var readOnly = new FileEditorViewModel(_local,
            new FileEntry("ReadOnly.cs", "/tmp/ReadOnly.cs", 0, FileEntryKind.File, "r--r--r--", null))
        {
            Text = "class A{\n}\n",
            IsReadOnly = true,
        };
        readOnly.FormatDocumentCommand.Execute(null);
        Assert.IsTrue(readOnly.HasError);
        StringAssert.Contains(readOnly.ErrorMessage, "只读");
        Assert.AreEqual("class A{\n}\n", readOnly.Text);
    }

    [TestMethod]
    public void Local_file_drag_paths_include_existing_local_entries_deduplicated_and_skip_remote_or_missing()
    {
        var file = Path.Combine(_dir, "a.txt");
        var folder = Path.Combine(_dir, "sub");
        File.WriteAllText(file, "a");
        Directory.CreateDirectory(folder);
        var entries = new List<FileEntry>
        {
            new("a.txt", file, 1, FileEntryKind.File, "rw-r--r--", null),
            new("sub", folder, 0, FileEntryKind.Directory, "rwxr-xr-x", null),
            new("a.txt", file, 1, FileEntryKind.File, "rw-r--r--", null),
            new("missing.txt", Path.Combine(_dir, "missing.txt"), 0, FileEntryKind.File, "rw-r--r--", null),
        };
        var paths = LocalFileDrag.ResolvePaths(_local, entries);
        Assert.HasCount(2, paths);
        Assert.AreEqual(file, paths[0]);
        Assert.AreEqual(folder, paths[1]);
        Assert.IsEmpty(LocalFileDrag.ResolvePaths(new RemoteDragStub(), entries));
    }

    private sealed class RemoteDragStub : IFileBackend
    {
        public bool IsRemote => true;
        public string Normalize(string path) => path;
        public string Combine(string directory, string name) => directory + "/" + name;
        public string Parent(string path) => path;
        public Task<IReadOnlyList<FileEntry>> ListAsync(string path, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<bool> ExistsAsync(string path, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task CreateDirectoryAsync(string path, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task RenameAsync(string path, string newName, bool overwrite = false, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task DeleteAsync(FileEntry entry, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task UploadAsync(string localPath, string remotePath, Action<long>? progress, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task DownloadAsync(string remotePath, string localPath, Action<long>? progress, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
