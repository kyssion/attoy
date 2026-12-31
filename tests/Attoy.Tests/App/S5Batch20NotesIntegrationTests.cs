using System.Text;
using System.Text.Json;
using Attoy.Ai;
using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.Core.Hosts;
using Attoy.Core.Records;
using Attoy.Core.Settings;
using Attoy.Infrastructure.Storage;
using Attoy.Mcp;
using Attoy.Notes;
using Attoy.Sync;

namespace Attoy.Tests.App;

[TestClass]
public sealed class S5Batch20NotesIntegrationTests
{
    private string _dir = null!;
    private ConfigStore _store = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-s5-note-int-" + Guid.NewGuid().ToString("N"));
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
    public void Note_local_markdown_sync_preserves_bom_newline_permissions_and_creates_conflict_copy()
    {
        var repo = new NoteRepository(_store);
        var service = new NoteFileLinkService(repo);
        var note = repo.Save(new Note { Title = "Runbook", Content = "line1\nline2" });
        var file = Path.Combine(_dir, "runbook.md");
        var initial = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes("disk one\r\ndisk two\r\n")).ToArray();
        File.WriteAllBytes(file, initial);

        var linked = service.LinkFile(note.Id, file, preferDisk: true);
        Assert.IsTrue(linked.Success, linked.Message);
        Assert.AreEqual("disk one\ndisk two\n", repo.GetNote(note.Id)!.Content);
        Assert.AreEqual(file, service.GetLink(note.Id)!.Path);
        var pushed = service.SyncNote(note.Id);
        Assert.AreEqual(NoteFileLinkService.StatusUnchanged, pushed.Status);

        // Note edit pushes atomically while preserving UTF-8 BOM and CRLF.
        repo.Save(repo.GetNote(note.Id)! with { Content = "note edit\nsecond line" });
        var push = service.SyncNote(note.Id);
        Assert.IsTrue(push.Success, push.Message);
        Assert.AreEqual(NoteFileLinkService.StatusPushed, push.Status);
        var written = File.ReadAllBytes(file);
        Assert.IsTrue(written.Length >= 3 && written[0] == 0xEF && written[1] == 0xBB && written[2] == 0xBF, "BOM must be preserved");
        var writtenText = Encoding.UTF8.GetString(written, 3, written.Length - 3);
        Assert.AreEqual("note edit\r\nsecond line", writtenText);
        Assert.DoesNotContain("\n", writtenText.Replace("\r\n", string.Empty));
        Assert.IsEmpty(Directory.GetFiles(_dir, ".*.tmp"));

        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            repo.Save(repo.GetNote(note.Id)! with { Content = "permission edit" });
            var permissionPush = service.SyncNote(note.Id);
            Assert.AreEqual(NoteFileLinkService.StatusPushed, permissionPush.Status, permissionPush.Message);
            Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
        }

        // External-only modification pulls into the note.
        File.WriteAllText(file, "external disk change");
        var pull = service.SyncNote(note.Id);
        Assert.AreEqual(NoteFileLinkService.StatusPulled, pull.Status, pull.Message);
        Assert.AreEqual("external disk change", repo.GetNote(note.Id)!.Content);
        Assert.IsFalse(service.GetLink(note.Id)!.HasUtf8Bom);
        Assert.AreEqual("\n", service.GetLink(note.Id)!.NewLine);

        // Concurrent draft + external change keeps disk and saves draft as conflict copy.
        repo.Save(repo.GetNote(note.Id)! with { Content = "draft conflict content" });
        File.WriteAllBytes(file, new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes("disk external conflict\r\n")).ToArray());
        var conflict = service.SyncNote(note.Id);
        Assert.IsTrue(conflict.Success, conflict.Message);
        Assert.AreEqual(NoteFileLinkService.StatusFileConflict, conflict.Status);
        Assert.IsNotNull(conflict.ConflictCopy);
        Assert.AreEqual("draft conflict content", conflict.ConflictCopy!.Content);
        StringAssert.Contains(conflict.ConflictCopy.Title, "冲突副本");
        Assert.AreEqual("disk external conflict\n", repo.GetNote(note.Id)!.Content);
        var diskAfterConflict = File.ReadAllBytes(file);
        Assert.AreEqual(0xEF, diskAfterConflict[0]);
        Assert.AreEqual("disk external conflict\r\n", Encoding.UTF8.GetString(diskAfterConflict, 3, diskAfterConflict.Length - 3));
        Assert.HasCount(2, repo.ListNotes());

        // Invalid UTF-8 / binary file is rejected without overwriting.
        var binary = Path.Combine(_dir, "binary.md");
        repo.Save(repo.GetNote(note.Id)! with { Content = "keep note" });
        File.WriteAllBytes(binary, [0xFF, 0xFE, 0x00, 0x01]);
        var badLink = service.LinkFile(note.Id, binary, preferDisk: false);
        Assert.IsFalse(badLink.Success);
        Assert.AreEqual(NoteFileLinkService.StatusInvalid, badLink.Status);
        Assert.IsTrue(File.Exists(binary));

        // Unlinked note reports not_linked.
        var unlinked = repo.Save(new Note { Title = "Unlinked", Content = "x" });
        Assert.AreEqual(NoteFileLinkService.StatusNotLinked, service.SyncNote(unlinked.Id).Status);
        service.UnlinkFile(note.Id);
        Assert.IsNull(service.GetLink(note.Id));
    }

    [TestMethod]
    public async Task Note_folder_sync_is_bidirectional_and_local_paths_never_sync_or_backup()
    {
        var repo = new NoteRepository(_store);
        var local = new NoteLocalStateStore(_store);
        var service = new NoteFileLinkService(repo, local);
        var folder = repo.SaveFolder(new NoteFolder { Name = "Notes" });
        var first = repo.Save(new Note { Title = "First Note", Content = "first body", FolderId = folder.Id });
        var second = repo.Save(new Note { Title = "Second/Note", Content = "second body", FolderId = folder.Id, Tags = ["tag"] });
        local.SaveDraft(new NoteDraft { NoteId = first.Id, Title = "Draft", Content = "local draft" });
        var directory = Path.Combine(_dir, "notes-folder");
        var linkedFolder = service.LinkFolder(folder.Id, directory);
        Assert.IsTrue(linkedFolder.Success, linkedFolder.Message);

        var initialSync = service.SyncFolder(folder.Id);
        Assert.IsTrue(initialSync.Success, initialSync.Message);
        Assert.AreEqual(2, initialSync.Pushed);
        Assert.IsTrue(File.Exists(Path.Combine(directory, "First Note.md")));
        Assert.IsTrue(File.Exists(Path.Combine(directory, "Second_Note.md")));
        Assert.AreEqual("first body", File.ReadAllText(Path.Combine(directory, "First Note.md")));

        // New external Markdown file becomes a note in the linked folder.
        var external = Path.Combine(directory, "External.md");
        await File.WriteAllTextAsync(external, "# External Title\n\nfrom disk");
        var pulled = service.SyncFolder(folder.Id);
        Assert.IsTrue(pulled.Success, pulled.Message);
        Assert.AreEqual(1, pulled.Created);
        var created = repo.ListNotes(folder.Id, includeSubfolders: true).Single(note => note.Title == "External Title");
        Assert.AreEqual("from disk", created.Content.Replace("# External Title\n\n", string.Empty));
        Assert.IsNotNull(local.GetLink(created.Id));

        // Note edit pushes back to the linked folder file.
        repo.Save(repo.GetNote(first.Id)! with { Content = "first updated" });
        var push = service.SyncFolder(folder.Id);
        Assert.IsTrue(push.Success, push.Message);
        Assert.AreEqual(1, push.Pushed);
        Assert.AreEqual("first updated", File.ReadAllText(Path.Combine(directory, "First Note.md")));

        Assert.AreEqual(SyncScope.Notes, SyncScopeMapper.ScopeForKind(RecordKinds.NoteRevision));
        Assert.IsTrue(SyncScopeMapper.IsIncluded(RecordKinds.NoteRevision, SyncScope.Notes));
        Assert.IsFalse(service.SyncFolder(folder.Id).Results.Any(result => result.Status == NoteFileLinkService.StatusFileConflict));

        // Link metadata and drafts live only in the device-local table and never enter records or backups.
        Assert.IsTrue(_store.Load().Local.Keys.Any(key => key.StartsWith(NoteLocalStateStore.LinkPrefix, StringComparison.Ordinal)));
        Assert.IsFalse(_store.Records().Any(record => record.Kind.StartsWith("note_link", StringComparison.Ordinal)));
        var backup = BackupService.Export(_store, "pw", new BackupOptions { IncludeLocal = true, Kdf = BackupKdfOptions.TestFast });
        var parsed = BackupService.Read(backup, "pw");
        Assert.IsFalse(parsed.Payload.Local!.Keys.Any(key => key.StartsWith(NoteLocalStateStore.LinkPrefix, StringComparison.Ordinal) ||
                                                            key.StartsWith(NoteLocalStateStore.DraftPrefix, StringComparison.Ordinal)));
        Assert.IsTrue(parsed.Payload.Records.Any(record => record.Kind == RecordKinds.NoteRevision));

        var restoreDir = Path.Combine(_dir, "restore");
        Directory.CreateDirectory(restoreDir);
        using var target = ConfigStore.Open(Path.Combine(restoreDir, "config.db"));
        var imported = BackupService.Import(target, backup, "pw");
        Assert.IsGreaterThan(0, imported.Applied);
        var restoredRepo = new NoteRepository(target);
        var restoredFirst = restoredRepo.GetNote(first.Id)!;
        Assert.AreEqual("first updated", restoredFirst.Content);
        Assert.IsGreaterThanOrEqualTo(2, restoredRepo.ListRevisions(first.Id).Count);
        Assert.IsNull(new NoteLocalStateStore(target).GetLink(first.Id));
        Assert.IsFalse(target.Load().Local.Keys.Any(key => key.StartsWith(NoteLocalStateStore.LinkPrefix, StringComparison.Ordinal) ||
                                                           key.StartsWith(NoteLocalStateStore.DraftPrefix, StringComparison.Ordinal)));

        // Three-store record sync converges notes/folders/revisions while keeping local paths local.
        var backend = new MemorySyncBackend();
        using var other = ConfigStore.Open(Path.Combine(_dir, "other.db"));
        var syncA = new SyncService(_store, backend, "sync-password", new SyncOptions { Scopes = SyncScope.Notes, Kdf = BackupKdfOptions.TestFast });
        var resultA = await syncA.SyncAsync();
        Assert.IsTrue(resultA.Success, resultA.Error);
        var syncB = new SyncService(other, backend, "sync-password", new SyncOptions { Scopes = SyncScope.Notes, Kdf = BackupKdfOptions.TestFast });
        var resultB = await syncB.SyncAsync();
        Assert.IsTrue(resultB.Success, resultB.Error);
        var otherRepo = new NoteRepository(other);
        Assert.AreEqual("first updated", otherRepo.GetNote(first.Id)!.Content);
        Assert.AreEqual("second body", otherRepo.GetNote(second.Id)!.Content);
        Assert.AreEqual("Notes", otherRepo.GetFolder(folder.Id)!.Name);
        Assert.IsGreaterThanOrEqualTo(2, otherRepo.ListRevisions(first.Id).Count);
        Assert.IsNull(new NoteLocalStateStore(other).GetLink(first.Id));
        Assert.IsEmpty(other.Load().Local.Keys.Where(key => key.StartsWith(NoteLocalStateStore.LinkPrefix, StringComparison.Ordinal)));
    }

    private sealed class MemorySyncBackend : ISyncBackend
    {
        public string Id => "memory";
        public SyncRemoteState? State { get; private set; }
        private int _version;
        public Task<SyncRemoteState?> FetchAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(State is null ? null : new SyncRemoteState(State.ETag, State.Payload?.ToArray()));
        public Task<SyncPushResult> PushAsync(SyncRemoteState? expected, byte[] encryptedPayload, CancellationToken cancellationToken = default)
        {
            if (!string.Equals(expected?.ETag, State?.ETag, StringComparison.Ordinal))
                return Task.FromResult(SyncPushResult.ConflictResult());
            State = new SyncRemoteState("etag-" + ++_version, encryptedPayload.ToArray());
            return Task.FromResult(SyncPushResult.Ok(State.ETag));
        }
    }


    [TestMethod]
    public async Task Note_sync_merges_non_overlapping_edits_and_creates_conflict_copies()
    {
        using var other = ConfigStore.Open(Path.Combine(_dir, "sync-b.db"));
        var backend = new MemorySyncBackend();
        var options = new SyncOptions { Scopes = SyncScope.Notes, Kdf = BackupKdfOptions.TestFast };
        var repoA = new NoteRepository(_store);
        var repoB = new NoteRepository(other);
        var syncA = new SyncService(_store, backend, "sync-password", options);
        var syncB = new SyncService(other, backend, "sync-password", options);
        var baseNote = repoA.Save(new Note { Title = "Sync Note", Content = "a\nb\nc" });
        Assert.IsTrue((await syncA.SyncAsync()).Success);
        Assert.IsTrue((await syncB.SyncAsync()).Success);
        Assert.AreEqual("a\nb\nc", repoB.GetNote(baseNote.Id)!.Content);

        // Non-overlapping concurrent edits merge cleanly without conflict copies.
        repoA.Save(repoA.GetNote(baseNote.Id)! with { Content = "A\nb\nc" });
        Assert.IsTrue((await syncA.SyncAsync()).Success);
        repoB.Save(repoB.GetNote(baseNote.Id)! with { Content = "a\nb\nC" });
        var cleanMerge = await syncB.SyncAsync();
        Assert.IsTrue(cleanMerge.Success, cleanMerge.Error);
        Assert.AreEqual(0, cleanMerge.NoteConflicts);
        Assert.AreEqual("A\nb\nC", repoB.GetNote(baseNote.Id)!.Content);
        Assert.HasCount(1, repoB.ListNotes());
        Assert.IsTrue((await syncA.SyncAsync()).Success);
        Assert.AreEqual("A\nb\nC", repoA.GetNote(baseNote.Id)!.Content);
        Assert.HasCount(1, repoA.ListNotes());

        // Overlapping concurrent edits keep the HLC winner as the original note and save the losing side as a conflict copy.
        repoA.Save(repoA.GetNote(baseNote.Id)! with { Content = "AAA\nb\nC" });
        Assert.IsTrue((await syncA.SyncAsync()).Success);
        repoB.Save(repoB.GetNote(baseNote.Id)! with { Content = "BBB\nb\nC" });
        var conflictResult = await syncB.SyncAsync();
        Assert.IsTrue(conflictResult.Success, conflictResult.Error);
        Assert.IsGreaterThan(0, conflictResult.NoteConflicts);
        var notesB = repoB.ListNotes();
        Assert.HasCount(2, notesB);
        Assert.IsTrue(notesB.Any(note => note.Content.Contains("AAA", StringComparison.Ordinal)));
        Assert.IsTrue(notesB.Any(note => note.Content.Contains("BBB", StringComparison.Ordinal)));
        Assert.IsTrue(notesB.Any(note => note.Title.Contains("冲突副本", StringComparison.Ordinal)));

        Assert.IsTrue((await syncA.SyncAsync()).Success);
        Assert.IsTrue((await syncB.SyncAsync()).Success);
        var notesA = repoA.ListNotes();
        Assert.HasCount(2, notesA);
        CollectionAssert.AreEquivalent(
            notesA.Select(note => note.Id + "|" + note.Title + "|" + note.Content).ToList(),
            repoB.ListNotes().Select(note => note.Id + "|" + note.Title + "|" + note.Content).ToList());
        var converge = await syncA.SyncAsync();
        Assert.IsTrue(converge.Success, converge.Error);
        Assert.AreEqual(0, converge.NoteConflicts);
        Assert.HasCount(2, repoA.ListNotes());
    }

    [TestMethod]
    public void Note_host_association_inline_markers_and_resolution_work()
    {
        var hosts = new HostCatalog(_store);
        var prod = hosts.Add(new Host { Label = "Prod", Address = "10.0.0.1", Port = 22, User = "root", Group = "prod" });
        var db = hosts.Add(new Host { Label = "DB", Address = "10.0.0.2", Port = 22, User = "deploy", Group = "prod" });
        var note = new Note
        {
            Title = "Links",
            Content = $"See {NoteHostLinkParser.BuildMarker(prod)} and {{@Host:gone@Address:10.9.9.9@User:root@Label:Deleted@}}",
            HostIds = [db.Id, "missing-host"],
            HostGroups = ["prod", "missing-group"],
        };
        var resolution = NoteHostAssociation.Resolve(note, hosts.List());
        Assert.IsTrue(resolution.ExplicitHosts.Any(host => host.Id == db.Id));
        Assert.IsTrue(resolution.GroupHosts.Any(host => host.Id == prod.Id));
        Assert.IsTrue(resolution.InlineHosts.Any(host => host.Id == prod.Id));
        Assert.HasCount(2, resolution.AllHosts);
        Assert.Contains("missing-host", resolution.UnresolvedHostIds);
        Assert.Contains("missing-group", resolution.UnresolvedGroups);
        Assert.HasCount(2, resolution.InlineReferences);
        Assert.IsTrue(resolution.InlineReferences[0].Resolved);
        Assert.IsFalse(resolution.InlineReferences[1].Resolved);
        StringAssert.Contains(note.Content, "Deleted@");

        // Resolving after host deletion keeps the raw marker text intact.
        hosts.Delete(prod.Id);
        var afterDelete = NoteHostAssociation.Resolve(note, hosts.List());
        Assert.IsFalse(afterDelete.InlineReferences[0].Resolved);
        StringAssert.Contains(note.Content, NoteHostLinkParser.BuildMarker(prod));
    }

    [TestMethod]
    public async Task Note_ai_mentions_context_and_mcp_tools_enforce_version_and_access()
    {
        var settings = new SettingsService(_store);
        var hosts = new HostCatalog(_store);
        var services = new AppServices(_store, settings, hosts, _dir);
        var repo = services.Notes;
        var note = repo.Save(new Note { Title = "Runbook", Content = "restart nginx with password=secret" });
        var context = AiNoteContextProvider.BuildContext(_store, "please use @note:Runbook");
        StringAssert.Contains(context, "restart nginx");
        Assert.DoesNotContain("password=secret", context);
        StringAssert.Contains(context, "password=***");

        var servicesForMention = AppServiceFactory.Create(_store, settings, hosts, _dir);
        using var main = new MainWindowViewModel(servicesForMention, ownsSessionState: false);
        var targets = main.GetAiMentionTargets();
        Assert.IsTrue(targets.Any(target => target.Id == "note:Runbook"));
        var mentions = AiMentionParser.FindMentions("check @note:Runbook for details", targets);
        Assert.HasCount(1, mentions);
        Assert.AreEqual("note:Runbook", mentions[0].Id);

        using var toolHost = new AiToolHost(services);
        var catalog = AiToolCatalog.CreateDefault();
        Assert.IsNotNull(catalog.All.SingleOrDefault(tool => tool.Name == "note_query"));
        Assert.IsNotNull(catalog.All.SingleOrDefault(tool => tool.Name == "note_edit"));
        var audit = new AiAuditLog(Path.Combine(_dir, "ai-audit.jsonl"));
        var adapter = new McpToolHandlerAdapter(catalog, toolHost, new AiApprovalGate(prompt: null), audit);

        var observed = await adapter.CallAsync("note_query", $"{{\"id\":\"{note.Id}\"}}", new McpToolContext("s", McpAccessLevel.Observe));
        Assert.IsTrue(observed.Success, observed.Output);
        StringAssert.Contains(observed.Output, "Runbook");
        StringAssert.Contains(observed.Output, note.RevisionId);

        var observeEdit = await adapter.CallAsync("note_edit", "{\"title\":\"X\"}", new McpToolContext("s", McpAccessLevel.Observe));
        Assert.IsFalse(observeEdit.Success);
        var askEdit = await adapter.CallAsync("note_edit", "{\"title\":\"X\"}", new McpToolContext("s", McpAccessLevel.Ask));
        Assert.IsFalse(askEdit.Success);

        var created = await adapter.CallAsync("note_edit", "{\"title\":\"MCP note\",\"content\":\"v1\",\"tags\":[\"mcp\"]}", new McpToolContext("s", McpAccessLevel.All));
        Assert.IsTrue(created.Success, created.Output);
        using var createdDoc = JsonDocument.Parse(created.Output);
        var createdId = createdDoc.RootElement.GetProperty("note").GetProperty("id").GetString()!;
        var revision1 = createdDoc.RootElement.GetProperty("note").GetProperty("revisionId").GetString()!;

        var missingRevision = await adapter.CallAsync("note_edit", $"{{\"id\":\"{createdId}\",\"content\":\"v2\"}}", new McpToolContext("s", McpAccessLevel.All));
        Assert.IsFalse(missingRevision.Success);

        var updated = await adapter.CallAsync("note_edit",
            $"{{\"id\":\"{createdId}\",\"expectedRevision\":\"{revision1}\",\"content\":\"v2\"}}",
            new McpToolContext("s", McpAccessLevel.All));
        Assert.IsTrue(updated.Success, updated.Output);
        using var updatedDoc = JsonDocument.Parse(updated.Output);
        var revision2 = updatedDoc.RootElement.GetProperty("note").GetProperty("revisionId").GetString()!;
        Assert.AreNotEqual(revision1, revision2);
        Assert.AreEqual("v2", repo.GetNote(createdId)!.Content);

        var stale = await adapter.CallAsync("note_edit",
            $"{{\"id\":\"{createdId}\",\"expectedRevision\":\"{revision1}\",\"content\":\"stale\"}}",
            new McpToolContext("s", McpAccessLevel.All));
        Assert.IsFalse(stale.Success);
        Assert.AreEqual("v2", repo.GetNote(createdId)!.Content);

        // MCP protocol filters note_edit out of observe/ask tool lists and exposes it in full access mode.
        var observeSession = new McpProtocolSession(adapter, McpAccessLevel.Observe, new McpAuditLogSink(audit), "observe");
        await observeSession.HandleJsonLineAsync("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-06-18\"}}");
        var observeList = await observeSession.HandleJsonLineAsync("{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/list\"}");
        StringAssert.Contains(observeList!, "note_query");
        Assert.DoesNotContain("\"note_edit\"", observeList!);
        var askSession = new McpProtocolSession(adapter, McpAccessLevel.Ask, new McpAuditLogSink(audit), "ask");
        await askSession.HandleJsonLineAsync("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-06-18\"}}");
        var askList = await askSession.HandleJsonLineAsync("{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/list\"}");
        Assert.DoesNotContain("\"note_edit\"", askList!);
        var allSession = new McpProtocolSession(adapter, McpAccessLevel.All, new McpAuditLogSink(audit), "all");
        await allSession.HandleJsonLineAsync("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-06-18\"}}");
        var allList = await allSession.HandleJsonLineAsync("{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/list\"}");
        StringAssert.Contains(allList!, "note_edit");
        var callResult = await allSession.HandleJsonLineAsync(
            $"{{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"tools/call\",\"params\":{{\"name\":\"note_query\",\"arguments\":{{\"id\":\"{createdId}\"}}}}}}");
        StringAssert.Contains(callResult!, "v2");

        // MCP edits respect local Markdown fingerprints: external disk edits are preserved and the MCP draft becomes a conflict copy.
        var linked = repo.Save(new Note { Title = "Linked MCP", Content = "initial content" });
        var markdownPath = Path.Combine(_dir, "linked-mcp.md");
        var link = new NoteFileLinkService(repo);
        Assert.IsTrue(link.LinkFile(linked.Id, markdownPath, preferDisk: false).Success);
        Assert.AreEqual(NoteFileLinkService.StatusPushed, link.SyncNote(linked.Id).Status);
        Assert.AreEqual("initial content", File.ReadAllText(markdownPath));
        File.WriteAllText(markdownPath, "external disk edit");
        var beforeEdit = repo.GetNote(linked.Id)!;
        var linkedEdit = await adapter.CallAsync("note_edit",
            $"{{\"id\":\"{linked.Id}\",\"expectedRevision\":\"{beforeEdit.RevisionId}\",\"content\":\"mcp draft edit\"}}",
            new McpToolContext("s", McpAccessLevel.All));
        Assert.IsTrue(linkedEdit.Success, linkedEdit.Output);
        using var linkedDoc = JsonDocument.Parse(linkedEdit.Output);
        Assert.AreEqual(NoteFileLinkService.StatusFileConflict, linkedDoc.RootElement.GetProperty("status").GetString());
        Assert.AreEqual("external disk edit", File.ReadAllText(markdownPath));
        Assert.AreEqual("external disk edit", repo.GetNote(linked.Id)!.Content);
        var copyId = linkedDoc.RootElement.GetProperty("conflictCopy").GetProperty("id").GetString()!;
        Assert.AreEqual("mcp draft edit", repo.GetNote(copyId)!.Content);
    }

    [TestMethod]
    public void Notes_panel_search_palette_and_editor_image_preview_integration_work()
    {
        var settings = new SettingsService(_store);
        var hosts = new HostCatalog(_store);
        var services = AppServiceFactory.Create(_store, settings, hosts, _dir);
        using var main = new MainWindowViewModel(services, ownsSessionState: false);
        var notesPage = new NotesPanelViewModel(services.Notes, services.Hosts, dataDirectory: _dir);
        notesPage.NewNoteCommand.Execute(null);
        notesPage.NoteTitle = "Palette Target";
        notesPage.Content = "unique needle content";
        notesPage.SaveCommand.Execute(null);

        main.OpenCommandPalette();
        main.CommandPaletteQuery = "unique needle";
        Assert.IsTrue(main.FilteredPaletteItems.Any(item => item.Title.Contains("Palette Target", StringComparison.Ordinal)));
        main.CommandPaletteQuery = "Palette Target";
        var paletteNote = main.FilteredPaletteItems.FirstOrDefault(item => item.Title.Contains("Palette Target", StringComparison.Ordinal));
        Assert.IsNotNull(paletteNote);
        paletteNote.Execute();
        var page = main.CurrentPage as NotesPanelViewModel;
        Assert.IsNotNull(page);
        Assert.AreEqual("Palette Target", page.NoteTitle);

        // Preview image loading from inline data URI and local linked directory.
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
        var images = new NoteImageService(_dir);
        var data = images.CreateDataUri(png);
        var loaded = images.LoadAsync(data, null).GetAwaiter().GetResult();
        Assert.AreEqual("PNG", loaded.Info.Format);
        var localDir = Path.Combine(_dir, "local-md");
        Directory.CreateDirectory(localDir);
        var localFile = Path.Combine(localDir, "doc.md");
        File.WriteAllText(localFile, "# Doc");
        File.WriteAllBytes(Path.Combine(localDir, "pic.png"), png);
        var localLoaded = new NoteImageService().LoadAsync("pic.png", localFile).GetAwaiter().GetResult();
        Assert.AreEqual(1, localLoaded.Info.Width);
        Assert.ThrowsExactly<NotSupportedException>(() => new NoteImageService().LoadAsync("../outside.png", localFile).GetAwaiter().GetResult());

        // Remote image download is bounded and probed via an injected HTTP handler.
        using var httpClient = new HttpClient(new PngHttpHandler(png));
        var remoteService = new NoteImageService(_dir, httpClient);
        var remoteLoaded = remoteService.LoadAsync("https://example.test/pixel.png", null).GetAwaiter().GetResult();
        Assert.AreEqual("PNG", remoteLoaded.Info.Format);

        // Table cells parse inline images, and the Markdown highlighter emits styled tokens.
        var tableBlocks = MarkdownParser.Parse("| A | B |\n| --- | --- |\n| ![pixel](data:image/png;base64,AAAA) | cell |");
        var table = tableBlocks.OfType<MarkdownTable>().Single();
        var cellInlines = MarkdownParser.ParseInlines(table.Rows[0][0]);
        Assert.IsTrue(cellInlines.Any(run => !string.IsNullOrEmpty(run.ImageUrl)));
        var highlighted = MarkdownSyntaxHighlighter.HighlightLines("# Heading\n\n```csharp\nvar x = 1;\n```");
        Assert.IsTrue(highlighted.SelectMany(line => line).Any(token => token.Kind is CodeTokenKind.Keyword or CodeTokenKind.String));
    }

    private sealed class PngHttpHandler(byte[] png) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(png),
            };
            response.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
            return Task.FromResult(response);
        }
    }
}
