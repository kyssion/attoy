using System.Text;
using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.Core.Hosts;
using Attoy.Core.Records;
using Attoy.Core.Settings;
using Attoy.Infrastructure.Storage;
using Attoy.Notes;

namespace Attoy.Tests.App;

[TestClass]
public sealed class S5Batch19NotesCoreTests
{
    private string _dir = null!;
    private ConfigStore _store = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-s5-notes-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _store = ConfigStore.Open(Path.Combine(_dir, "config.db"));
    }

    [TestCleanup]
    public void Cleanup()
    {
        _store.Dispose();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public void Note_folders_tree_tags_pin_sort_search_batch_delete_reorder_and_limits_work()
    {
        var repo = new NoteRepository(_store);
        var work = repo.SaveFolder(new NoteFolder { Name = "Work" });
        var sub = repo.SaveFolder(new NoteFolder { Name = "Sub", ParentId = work.Id });
        Assert.HasCount(2, repo.ListFolders());
        Assert.AreEqual(sub.Id, repo.GetFolder(sub.Id)!.Id);
        Assert.ThrowsExactly<NoteValidationException>(() => repo.SaveFolder(new NoteFolder { Id = work.Id, Name = work.Name, ParentId = sub.Id }));
        Assert.ThrowsExactly<NoteValidationException>(() => repo.SaveFolder(new NoteFolder { Name = "Orphan", ParentId = "missing" }));
        Assert.ThrowsExactly<NoteValidationException>(() => repo.MoveFolder(work.Id, sub.Id));
        Assert.AreEqual(sub.Id, repo.MoveFolder(sub.Id, string.Empty)!.Id);
        Assert.AreEqual(string.Empty, repo.GetFolder(sub.Id)!.ParentId);
        Assert.AreEqual(work.Id, repo.MoveFolder(sub.Id, work.Id)!.ParentId);

        var alpha = repo.Save(new Note { Title = "Alpha", Content = "first content", FolderId = work.Id, Tags = ["ops", "prod"], IsPinned = true, HostIds = ["h1"], HostGroups = ["g1"] });
        var beta = repo.Save(new Note { Title = "Beta", Content = "second content", FolderId = sub.Id, Tags = ["prod"] });
        var gamma = repo.Save(new Note { Title = "Gamma", Content = "third content", Tags = ["personal"] });
        Assert.HasCount(3, repo.ListNotes());
        Assert.HasCount(2, repo.ListNotes(work.Id, includeSubfolders: true));
        Assert.HasCount(1, repo.ListNotes(work.Id, includeSubfolders: false));
        Assert.AreEqual("Alpha", repo.ListNotes()[0].Title, "pinned note stays first");

        Assert.HasCount(1, repo.SearchNotes("third"));
        Assert.HasCount(1, repo.SearchNotes("ops"));
        Assert.HasCount(2, repo.SearchNotes("", tag: "prod"));
        Assert.HasCount(1, repo.SearchNotes("", folderId: work.Id, includeSubfolders: false));
        Assert.HasCount(2, repo.SearchNotes("", folderId: work.Id, includeSubfolders: true));
        Assert.HasCount(1, repo.SearchNotes("g1"));
        Assert.IsEmpty(repo.SearchNotes("nothing-matches"));

        Assert.IsTrue(repo.ReorderNotes([gamma.Id, beta.Id, alpha.Id]));
        var custom = repo.ListNotes().Where(note => !note.IsPinned).ToList();
        Assert.AreEqual(gamma.Id, custom[0].Id);
        Assert.AreEqual(beta.Id, custom[1].Id);
        Assert.IsGreaterThan(0, repo.GetNote(gamma.Id)!.SortOrder);

        Assert.AreEqual(work.Id, repo.MoveNoteToFolder(gamma.Id, work.Id)!.FolderId);
        Assert.IsNull(repo.MoveNoteToFolder(gamma.Id, "missing-folder"));

        var deleted = repo.DeleteMany([alpha.Id, beta.Id]);
        Assert.HasCount(2, deleted);
        Assert.HasCount(1, repo.ListNotes());

        var tooLong = repo.Save(new Note { Title = "Large", Content = new string('x', 900 * 1024) });
        Assert.AreEqual(900 * 1024, tooLong.Content.Length);
        Assert.ThrowsExactly<NoteValidationException>(() => repo.Save(new Note { Title = "Too large", Content = new string('x', Note.MaxContentLength + 1) }));
        Assert.ThrowsExactly<NoteValidationException>(() => repo.Save(new Note { Title = "Payload too large", Content = new string('x', Note.MaxContentLength) }));

        Assert.IsTrue(repo.DeleteFolder(sub.Id));
        Assert.AreEqual(string.Empty, repo.GetFolder(sub.Id) is null ? string.Empty : "left");
        repo.SaveFolder(new NoteFolder { Name = "Temp" });
        var temp = repo.ListFolders().Single(folder => folder.Name == "Temp");
        var inTemp = repo.Save(new Note { Title = "Moved out", Content = "x", FolderId = temp.Id });
        Assert.IsTrue(repo.DeleteFolder(temp.Id));
        Assert.AreEqual(string.Empty, repo.GetNote(inTemp.Id)!.FolderId);
    }

    [TestMethod]
    public void Note_revisions_ancestor_chain_merge_fast_forward_and_conflict_copy_work()
    {
        var repo = new NoteRepository(_store);
        var baseNote = repo.Save(new Note { Title = "Runbook", Content = "a\nb\nc", Tags = ["ops"] });
        Assert.AreEqual(1, baseNote.Revision);
        Assert.HasCount(1, repo.ListRevisions(baseNote.Id));

        var local = repo.Save(baseNote with { Content = "A\nb\nc" });
        Assert.AreEqual(2, local.Revision);
        Assert.HasCount(2, repo.ListRevisions(local.Id));
        Assert.AreEqual(baseNote.RevisionId, local.ParentRevisionId);

        var remoteRevision = new NoteRevision
        {
            Id = "noterev_remote_1", NoteId = baseNote.Id, Revision = 2, ParentId = baseNote.RevisionId,
            Title = "Runbook", Content = "a\nb\nC", Tags = ["ops"], CreatedAt = DateTimeOffset.UtcNow.ToString("O"),
        };
        var remote = baseNote with { Revision = 2, RevisionId = remoteRevision.Id, ParentRevisionId = baseNote.RevisionId, Content = "a\nb\nC" };
        var merged = repo.MergeIncoming(remote, [remoteRevision, .. repo.ListRevisions(baseNote.Id).Where(r => r.Revision == 1)]);
        Assert.AreEqual(0, merged.Conflicts);
        Assert.IsNull(merged.ConflictCopy);
        Assert.AreEqual("A\nb\nC", merged.Saved.Content);
        Assert.Contains("noterev_remote_1", repo.ListRevisions(baseNote.Id).Select(revision => revision.Id).ToList());

        // Fast-forward: one side descends from the other.
        var remoteRevision2 = new NoteRevision
        {
            Id = "noterev_remote_2", NoteId = baseNote.Id, Revision = 4, ParentId = merged.Saved.RevisionId,
            Title = "Runbook 2", Content = "A\nb\nC2", Tags = ["ops"], CreatedAt = DateTimeOffset.UtcNow.ToString("O"),
        };
        var remote2 = merged.Saved with { Revision = 4, RevisionId = remoteRevision2.Id, ParentRevisionId = merged.Saved.RevisionId, Title = "Runbook 2", Content = "A\nb\nC2" };
        var fastForward = repo.MergeIncoming(remote2, [remoteRevision2]);
        Assert.AreEqual(0, fastForward.Conflicts);
        Assert.AreEqual("Runbook 2", fastForward.Saved.Title);
        Assert.AreEqual("A\nb\nC2", fastForward.Saved.Content);

        // Concurrent overlapping edit produces conflict markers plus a conflict-copy note.
        var conflictBaseId = fastForward.Saved.RevisionId;
        var localEdit = repo.Save(fastForward.Saved with { Content = "A\nb\nLOCAL" });
        var remoteRev3 = new NoteRevision
        {
            Id = "noterev_remote_3", NoteId = baseNote.Id, Revision = 5, ParentId = conflictBaseId,
            Title = "Runbook 2", Content = "A\nb\nREMOTE", Tags = ["ops"], CreatedAt = DateTimeOffset.UtcNow.ToString("O"),
        };
        var remote3 = fastForward.Saved with { Revision = 5, RevisionId = remoteRev3.Id, ParentRevisionId = conflictBaseId, Content = "A\nb\nREMOTE" };
        var conflict = repo.MergeIncoming(remote3, [remoteRev3]);
        Assert.IsGreaterThan(0, conflict.Conflicts);
        Assert.IsNotNull(conflict.ConflictCopy);
        Assert.AreEqual("A\nb\nREMOTE", conflict.ConflictCopy!.Content);
        StringAssert.Contains(conflict.ConflictCopy.Title, "冲突副本");
        StringAssert.Contains(conflict.Saved.Content, "<<<<<<< local");
        StringAssert.Contains(conflict.Saved.Content, "REMOTE");
        Assert.AreEqual(localEdit.Id, conflict.Saved.Id);
        Assert.AreEqual(2, repo.ListNotes().Count(note => note.Title.StartsWith("Runbook 2", StringComparison.Ordinal)));

        // Restore an older revision.
        var oldest = repo.ListRevisions(baseNote.Id).OrderBy(revision => revision.Revision).First();
        var restored = repo.RestoreRevision(baseNote.Id, oldest.Id)!;
        Assert.AreEqual("a\nb\nc", restored.Content);
        Assert.AreEqual(baseNote.Title, restored.Title);

        // Revision retention is bounded.
        var churn = repo.Save(new Note { Title = "Churn", Content = "0" });
        for (var i = 1; i <= 60; i++) churn = repo.Save(churn with { Content = i.ToString() });
        Assert.IsLessThanOrEqualTo(NoteRepository.MaxRevisionsPerNote, repo.ListRevisions(churn.Id).Count);

        // SaveChecked detects stale revision ids.
        var stale = repo.SaveChecked(churn with { Content = "ok" }, churn.RevisionId);
        Assert.AreEqual("ok", stale.Content);
        Assert.ThrowsExactly<NoteRevisionConflictException>(() => repo.SaveChecked(churn with { Content = "stale" }, churn.RevisionId));
    }

    [TestMethod]
    public void Note_markdown_codec_import_export_limit_and_atomic_file_roundtrip_work()
    {
        var note = new Note
        {
            Title = "Deploy \"prod\" \\ guide",
            Content = "# Heading\n\nBody with `code`\n",
            Tags = ["ops", "prod"],
            HostIds = ["host-1"],
            HostGroups = ["prod-group"],
            IsPinned = true,
        };
        var markdown = NoteMarkdownCodec.Export(note);
        StringAssert.StartsWith(markdown, "---\n");
        var imported = NoteMarkdownCodec.Import(markdown, string.Empty);
        Assert.AreEqual(note.Title, imported.Title);
        Assert.AreEqual(note.Content, imported.Content);
        CollectionAssert.AreEqual(note.Tags.ToList(), imported.Tags.ToList());
        CollectionAssert.AreEqual(note.HostIds.ToList(), imported.HostIds.ToList());
        CollectionAssert.AreEqual(note.HostGroups.ToList(), imported.HostGroups.ToList());
        Assert.IsTrue(imported.IsPinned);

        var fallback = NoteMarkdownCodec.Import("\uFEFF# From file\n\ncontent", string.Empty, "my-note.md");
        Assert.AreEqual("From file", fallback.Title);
        Assert.AreEqual("# From file\n\ncontent", fallback.Content);

        var path = Path.Combine(_dir, "export.md");
        NoteMarkdownCodec.ExportToFile(note, path);
        Assert.IsTrue(File.Exists(path));
        var fromFile = NoteMarkdownCodec.ImportFromFile(path);
        Assert.AreEqual(note.Title, fromFile.Title);
        Assert.AreEqual(note.Content, fromFile.Content);

        var huge = new string('x', Note.MaxContentLength + 10);
        Assert.ThrowsExactly<NoteValidationException>(() => NoteMarkdownCodec.Export(note with { Content = huge }));
        var hugePath = Path.Combine(_dir, "huge.md");
        File.WriteAllText(hugePath, huge);
        Assert.ThrowsExactly<NoteValidationException>(() => NoteMarkdownCodec.ImportFromFile(hugePath));

        var exactLimit = new string('a', 900_000);
        var near = NoteMarkdownCodec.Import(exactLimit, "near");
        Assert.AreEqual(900_000, near.Content.Length);
    }

    [TestMethod]
    public void Notes_panel_folders_sort_tags_batch_delete_reorder_markdown_tools_and_revisions_work()
    {
        var repo = new NoteRepository(_store);
        var hosts = new HostCatalog(_store);
        var host = hosts.Add(new Host { Label = "Prod", Address = "10.0.0.1", Port = 22, User = "root", Group = "prod" });
        var vm = new NotesPanelViewModel(repo, hosts, dataDirectory: _dir);

        var folder = vm.NewFolder("Work");
        Assert.IsNotNull(folder);
        var child = vm.NewFolder("Child", folder.Id);
        Assert.IsNotNull(child);
        Assert.HasCount(2, vm.FolderNodes);
        Assert.AreEqual(1, vm.FolderNodes.Single(node => node.Id == child.Id).Depth);

        vm.NewNoteCommand.Execute(null);
        vm.NoteTitle = "Zeta";
        vm.Content = "Alpha content with **bold**";
        vm.TagsText = "tag1, tag2";
        vm.IsPinned = false;
        Assert.IsTrue(vm.IsDirty);
        vm.SaveCommand.Execute(null);
        Assert.IsFalse(vm.IsDirty, vm.StatusMessage);
        var zeta = vm.Notes.Single();
        Assert.AreEqual("Zeta", zeta.Title);
        Assert.HasCount(1, vm.Revisions);

        vm.NewNoteCommand.Execute(null);
        vm.NoteTitle = "Beta";
        vm.Content = "beta body";
        vm.TagsText = "tag2";
        vm.SaveCommand.Execute(null);
        vm.NewNoteCommand.Execute(null);
        vm.NoteTitle = "Alpha";
        vm.Content = "alpha body";
        vm.SaveCommand.Execute(null);
        vm.NewNoteCommand.Execute(null);
        vm.NoteTitle = "Moved";
        vm.Content = "moved body";
        vm.TagsText = "tag1";
        vm.SaveCommand.Execute(null);
        var movedId = vm.SelectedNote!.Id;
        vm.MoveNoteToFolder(vm.SelectedNote!, folder.Id);
        Assert.AreEqual(folder.Id, repo.GetNote(movedId)!.FolderId);

        Assert.IsTrue(vm.SelectFolder(folder.Id));
        Assert.HasCount(1, vm.FilteredNotes);
        Assert.AreEqual("Moved", vm.FilteredNotes[0].Title);
        Assert.IsTrue(vm.SelectFolder(null));
        Assert.HasCount(4, vm.FilteredNotes);

        vm.SelectTagCommand.Execute("tag2");
        Assert.HasCount(2, vm.FilteredNotes);
        vm.SelectTagCommand.Execute("tag2");
        Assert.HasCount(4, vm.FilteredNotes);
        vm.SearchQuery = "beta body";
        Assert.HasCount(1, vm.FilteredNotes);
        vm.SearchQuery = string.Empty;

        vm.SelectedSort = vm.SortOptions.Single(option => option.Value == "title");
        Assert.AreEqual("Alpha", vm.FilteredNotes[0].Title);
        vm.SelectedSort = vm.SortOptions.Single(option => option.Value == "updated");
        Assert.HasCount(4, vm.Notes);

        // Drag/drop-style reorder and up/down.
        var alphaItem = vm.Notes.Single(item => item.Title == "Alpha");
        var betaItem = vm.Notes.Single(item => item.Title == "Beta");
        Assert.IsTrue(vm.MoveNote(alphaItem, betaItem));
        Assert.IsTrue(vm.MoveNoteBy(alphaItem, 1));
        vm.SelectedSort = vm.SortOptions.Single(option => option.Value == "custom");
        Assert.HasCount(4, vm.FilteredNotes);

        // Batch selection/delete.
        vm.SetNoteSelection(betaItem, true);
        vm.SetNoteSelection(alphaItem, true);
        Assert.AreEqual(2, vm.SelectedCount);
        Assert.AreEqual(2, vm.DeleteSelectedCore());
        Assert.HasCount(2, vm.Notes);
        Assert.AreEqual(0, vm.SelectedCount);

        // Draft restore across a fresh view-model.
        vm.SelectNoteById(zeta.Id);
        Assert.IsNotNull(vm.SelectedNote);
        vm.Content = "unsaved draft content";
        Assert.IsTrue(vm.IsDirty);
        var vm2 = new NotesPanelViewModel(repo, hosts, dataDirectory: _dir);
        vm2.SelectNoteById(zeta.Id);
        Assert.IsTrue(vm2.IsDirty);
        Assert.AreEqual("unsaved draft content", vm2.Content);
        StringAssert.Contains(vm2.StatusMessage, "草稿");
        vm2.DiscardChanges();
        Assert.AreEqual("Alpha content with **bold**", vm2.Content);
        Assert.IsFalse(vm2.IsDirty);

        // Markdown formatting toolbar + find/replace + preview + scroll sync.
        vm2.Content = "hello world";
        vm2.SetEditorSelection(0, 5);
        vm2.FormatBoldCommand.Execute(null);
        Assert.AreEqual("**hello** world", vm2.Content);
        Assert.AreEqual(2, vm2.SelectionStart);
        vm2.FormatItalicCommand.Execute(null);
        Assert.IsTrue(vm2.Content.Contains("*hello*", StringComparison.Ordinal));
        vm2.SetEditorSelection(0, 0);
        vm2.FormatHeading2Command.Execute(null);
        StringAssert.StartsWith(vm2.Content, "## ");
        vm2.FormatTableCommand.Execute(null);
        StringAssert.Contains(vm2.Content, "| Column 1 | Column 2 |");
        vm2.FormatBulletListCommand.Execute(null);
        vm2.FormatQuoteCommand.Execute(null);
        StringAssert.Contains(vm2.Content, "> ");

        vm2.FindText = "hello";
        vm2.ReplaceText = "hi";
        Assert.AreEqual(1, vm2.ReplaceAllMatches());
        StringAssert.Contains(vm2.Content, "hi");
        vm2.FindText = "hi";
        Assert.IsTrue(vm2.FindNextMatch());
        vm2.TogglePreviewCommand.Execute(null);
        Assert.IsTrue(vm2.IsPreviewVisible);
        Assert.AreEqual(150, vm2.MapPreviewScrollOffset(50, 200, 100, 400, 100), 0.001);
        Assert.IsNotEmpty(vm2.Preview.Blocks);

        // Image insertion: data URI paste, local path, remote URL validation.
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
        vm2.SetEditorSelection(0, 0);
        Assert.IsTrue(vm2.InsertPastedImage(png));
        StringAssert.Contains(vm2.Content, "data:image/png;base64,");
        Assert.IsFalse(vm2.InsertRemoteImage("file:///etc/passwd"));
        Assert.IsTrue(vm2.InsertRemoteImage("https://example.com/image.png", "remote"));
        StringAssert.Contains(vm2.Content, "![remote](https://example.com/image.png)");
        var localImage = Path.Combine(_dir, "pixel.png");
        File.WriteAllBytes(localImage, png);
        Assert.IsTrue(vm2.InsertImageFromLocalPath(localImage, "local"));
        StringAssert.Contains(vm2.Content, "![local](");

        // Export/import through view-model.
        var exportPath = Path.Combine(_dir, "panel-export.md");
        Assert.AreEqual(exportPath, vm2.ExportMarkdown(exportPath));
        Assert.IsNotNull(vm2.ImportMarkdown(exportPath));
        Assert.IsGreaterThan(2, vm2.Notes.Count);

        // Revisions restore through view-model.
        vm2.SelectNoteById(zeta.Id);
        vm2.Content = "second revision";
        vm2.SaveCommand.Execute(null);
        Assert.IsGreaterThanOrEqualTo(2, vm2.Revisions.Count);
        vm2.SelectedRevision = vm2.Revisions.OrderBy(item => item.Revision.Revision).First();
        Assert.IsTrue(vm2.RestoreSelectedRevision());
        Assert.AreEqual("Alpha content with **bold**", vm2.Content);

        // Host association + inline host marker.
        vm2.SetHostLinked(host.Id, true);
        Assert.IsTrue(vm2.InsertHostMarker(host.Id));
        StringAssert.Contains(vm2.Content, "{@Host:");
        Assert.IsNotNull(vm2.InlineHostReferences.FirstOrDefault(reference => reference.IsResolved));
        Assert.IsNotNull(vm2.SaveCore());
        Assert.Contains(host.Id, repo.GetNote(zeta.Id)!.HostIds);
        vm2.SetHostGroupLinked("prod", true);
        Assert.IsNotNull(vm2.SaveCore());
        Assert.Contains("prod", repo.GetNote(zeta.Id)!.HostGroups);
    }

    [TestMethod]
    public void Notes_panel_save_detects_revision_conflict_creates_copy_and_folder_move_host_filter_work()
    {
        var repo = new NoteRepository(_store);
        var hosts = new HostCatalog(_store);
        var prod = hosts.Add(new Host { Label = "ProdBox", Address = "10.0.0.1", Port = 22, User = "root", Group = "edge", Tags = ["web"] });
        var db = hosts.Add(new Host { Label = "DBServer", Address = "10.0.0.2", Port = 22, User = "deploy", Group = "data", Tags = ["sql"] });
        var vm = new NotesPanelViewModel(repo, hosts, dataDirectory: _dir);

        var folderA = vm.NewFolder("Folder A")!;
        var folderB = vm.NewFolder("Folder B")!;
        Assert.IsTrue(vm.MoveFolder(folderB.Id, folderA.Id));
        Assert.AreEqual(folderA.Id, repo.GetFolder(folderB.Id)!.ParentId);
        Assert.IsFalse(vm.MoveFolder(folderA.Id, folderB.Id));
        StringAssert.Contains(vm.StatusMessage, "文件夹");
        var moving = vm.FolderNodes.Single(node => node.Id == folderB.Id);
        Assert.IsTrue(vm.MoveFolderOnDrop(moving, null));
        Assert.AreEqual(string.Empty, repo.GetFolder(folderB.Id)!.ParentId);

        vm.HostPickerQuery = "10.0.0.2";
        Assert.HasCount(1, vm.FilteredHostOptions);
        Assert.AreEqual(db.Id, vm.FilteredHostOptions[0].Id);
        vm.HostPickerQuery = "edge";
        Assert.HasCount(1, vm.FilteredHostOptions);
        Assert.AreEqual(prod.Id, vm.FilteredHostOptions[0].Id);
        vm.HostPickerQuery = "sql";
        Assert.HasCount(1, vm.FilteredHostOptions);
        Assert.AreEqual(db.Id, vm.FilteredHostOptions[0].Id);
        vm.HostPickerQuery = string.Empty;
        Assert.HasCount(2, vm.FilteredHostOptions);

        vm.NewNoteCommand.Execute(null);
        vm.NoteTitle = "Local Base";
        vm.Content = "base body";
        vm.TagsText = "tag1";
        vm.SetHostLinked(prod.Id, true);
        vm.SaveCommand.Execute(null);
        var noteId = vm.SelectedNote!.Id;

        // Concurrent remote edit changes the stored revision; the stale editor save must keep remote and create a conflict copy.
        var remoteEdit = repo.Save(repo.GetNote(noteId)! with { Title = "Remote Title", Content = "remote body" });
        vm.NoteTitle = "Local Title";
        vm.Content = "local draft body";
        Assert.IsTrue(vm.IsDirty);
        Assert.IsNull(vm.SaveCore());
        StringAssert.Contains(vm.StatusMessage, "冲突");
        var stored = repo.GetNote(noteId)!;
        Assert.AreEqual("Remote Title", stored.Title);
        Assert.AreEqual("remote body", stored.Content);
        Assert.AreEqual(remoteEdit.RevisionId, stored.RevisionId);
        var notes = repo.ListNotes();
        Assert.HasCount(2, notes);
        var copy = notes.Single(note => note.Id != noteId);
        StringAssert.Contains(copy.Title, "冲突副本");
        Assert.AreEqual("local draft body", copy.Content);
        CollectionAssert.AreEqual(new[] { "tag1" }, copy.Tags.ToList());
        CollectionAssert.AreEqual(new[] { prod.Id }, copy.HostIds.ToList());
        Assert.AreEqual("remote body", vm.Content);
        Assert.IsFalse(vm.IsDirty);
        Assert.IsNull(new NoteLocalStateStore(_store).GetDraft(noteId));

        // Remote deletion while editing also preserves the draft as a new note.
        vm.Content = "draft after remote delete";
        Assert.IsTrue(repo.Delete(noteId));
        Assert.IsNull(vm.SaveCore());
        Assert.IsNull(repo.GetNote(noteId));
        var preserved = repo.ListNotes().FirstOrDefault(note => note.Content == "draft after remote delete");
        Assert.IsNotNull(preserved);
        StringAssert.Contains(preserved.Title, "冲突副本");
    }
}
