using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Attoy.Ai;
using Attoy.App.Controls;
using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.Core.Hosts;
using Attoy.Core.Records;
using Attoy.Core.Settings;
using Attoy.Core.Snippets;
using Attoy.Core.Triggers;
using Attoy.Import;
using Attoy.Infrastructure.Storage;
using Attoy.Security;
using Attoy.Terminal;

namespace Attoy.Tests.App;

[TestClass]
public sealed class S4CompletionTests
{
    private static string TempDir(string prefix)
    {
        var dir = Path.Combine(Path.GetTempPath(), prefix + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [TestMethod]
    public void Terminal_inline_image_protocols_decode_kitty_iterm2_sixel_and_emulator_updates()
    {
        var state = new TerminalImageState();
        Assert.IsTrue(state.FeedApc("Gf=100,a=T,s=2,v=2,c=2,r=1,m=0;QUJDRA==", 3, 4));
        Assert.HasCount(1, state.Images);
        Assert.AreEqual("kitty", state.Images[0].Protocol);
        Assert.AreEqual(2, state.Images[0].Width);
        Assert.AreEqual(3, state.Images[0].Row);
        Assert.AreEqual("ABCD", Encoding.UTF8.GetString(state.Images[0].Data));

        // Chunked Kitty transfer.
        Assert.IsTrue(state.FeedApc("Gf=100,s=1,v=1,m=1;QUJ", 0, 0));
        Assert.IsTrue(state.FeedApc("Gm=0;DRA==", 0, 0));
        Assert.AreEqual("ABCD", Encoding.UTF8.GetString(state.Images[^1].Data));

        Assert.IsTrue(state.FeedOsc1337("File=inline=1:QUJD"));
        Assert.AreEqual("iterm2", state.Images[^1].Protocol);
        Assert.IsFalse(state.FeedOsc1337("File=inline=0:QUJD"));

        Assert.IsTrue(state.FeedSixel("q#0;2;100;0;0~"));
        var sixel = state.Images[^1];
        Assert.AreEqual("sixel", sixel.Protocol);
        Assert.AreEqual(1, sixel.Width);
        Assert.AreEqual(6, sixel.Height);
        Assert.AreEqual((byte)255, sixel.Rgba![0]);
        Assert.AreEqual((byte)0, sixel.Rgba[1]);

        var engine = new TerminalEmulator(20, 5);
        engine.Feed(Encoding.UTF8.GetBytes("\x1b_Gf=100,a=T,m=0;QUJD\x1b\\"));
        Assert.HasCount(1, engine.InlineImages);
        engine.Feed(Encoding.UTF8.GetBytes("\x1b]1337;File=inline=1:QUJD\x07"));
        Assert.HasCount(2, engine.InlineImages);
        engine.ClearInlineImages();
        Assert.IsEmpty(engine.InlineImages);
        Assert.IsFalse(state.FeedApc("Gf=999,a=T,m=0;QUJD"));
    }

    [TestMethod]
    public void Terminal_command_blocks_fold_win32_input_mode_and_preferences_are_wired()
    {
        var engine = new TerminalEmulator(40, 8);
        engine.Feed(Encoding.UTF8.GetBytes("\x1b]133;A\u0007prompt$ \x1b]133;C\u0007cmd\r\nline2\r\n\x1b]133;D;0\u0007"));
        Assert.HasCount(1, engine.CommandBlockRanges);
        var range = engine.CommandBlockRanges[0];
        Assert.IsGreaterThanOrEqualTo(range.StartRow, range.EndRow);
        engine.CollapseCommandBlock(0);
        Assert.IsTrue(engine.IsCommandBlockCollapsed(0));
        engine.CollapseCommandBlock(0, false);
        Assert.IsFalse(engine.IsCommandBlockCollapsed(0));
        engine.Feed(Encoding.UTF8.GetBytes("\x1b[?9001h"));
        Assert.IsTrue(engine.Win32InputMode);
        engine.Feed(Encoding.UTF8.GetBytes("\x1b[?9001l"));
        Assert.IsFalse(engine.Win32InputMode);

        var dir = TempDir("attoy-s4-prefs");
        try
        {
            using var store = ConfigStore.Open(Path.Combine(dir, "config.db"));
            var settings = new SettingsService(store);
            settings.Set("terminal_ligatures", false);
            settings.Set("terminal_cursor_trail", "smooth");
            settings.Set("terminal_scrollbar_width", 18);
            settings.Set("terminal_predictive_echo", true);
            var prefs = TerminalPreferences.FromSettings(settings);
            Assert.IsFalse(prefs.Ligatures);
            Assert.AreEqual("smooth", prefs.CursorTrail);
            Assert.AreEqual(18, prefs.ScrollBarWidth);
            Assert.IsTrue(prefs.PredictiveEcho);
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [TestMethod]
    public async Task Shell_enhancements_powershell_wsl_remembered_directory_completion_and_catalog_mirror()
    {
        StringAssert.Contains(Attoy.Protocols.Local.ShellIntegrationSetup.PowerShellIntegration, "133;C");
        StringAssert.Contains(Attoy.Protocols.Local.ShellIntegrationSetup.PowerShellIntegration, "133;D;");
        StringAssert.Contains(Attoy.Protocols.Ssh.RemoteShellIntegration.BuildPowerShellCommand(), "powershell");
        StringAssert.Contains(Attoy.Protocols.Ssh.RemoteShellIntegration.PowerShellScript, "133;B");
        Assert.AreEqual("/mnt/c/Users/alice", WslPathMapper.ToWslPath(@"C:\Users\alice"));
        Assert.AreEqual(@"C:\Users\alice", WslPathMapper.ToWindowsPath("/mnt/c/Users/alice"));
        Assert.AreEqual("/home/alice", WslPathMapper.ToWslPath(@"\\wsl.localhost\Ubuntu\home\alice"));
        Assert.AreEqual(@"\\wsl.localhost\Ubuntu\home\alice", WslPathMapper.ToWindowsPath("/home/alice", "Ubuntu"));
        Assert.IsTrue(ShellPromptIdleValidator.IsStrictIdlePrompt("user@host:~$ ", false));
        Assert.IsFalse(ShellPromptIdleValidator.IsStrictIdlePrompt("user@host:~$ something", true));
        Assert.IsFalse(ShellPromptIdleValidator.IsStrictIdlePrompt("running", false));
        Assert.AreEqual(" --pretty", InlineCompletion.Suffix("git", ["git --pretty", "git status"]));

        var dir = TempDir("attoy-s4-shell");
        try
        {
            using var store = ConfigStore.Open(Path.Combine(dir, "config.db"));
            var settings = new SettingsService(store);
            var remembered = new RememberedDirectoryStore(settings);
            Assert.IsTrue(remembered.Set("host-a", "/srv/app"));
            Assert.AreEqual("/srv/app", remembered.Get("host-a"));
            Assert.IsFalse(remembered.Set("host-a", "bad\npath"));
            Assert.IsTrue(remembered.Set("host-a", null));
            Assert.IsNull(remembered.Get("host-a"));
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }

        var calls = 0;
        var handler = new DelegateHandler((_, _) =>
        {
            calls++;
            return calls == 1
                ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("ls -la\ngit status\nbad\u0001\n", Encoding.UTF8) };
        });
        var updater = new CommandCatalogUpdater(new HttpClient(handler));
        var result = await updater.FetchAsync(["https://mirror1.example/commands.txt", "https://mirror2.example/commands.txt"]);
        Assert.IsTrue(result.Success);
        CollectionAssert.AreEqual(new[] { "git status", "ls -la" }, result.Commands.ToList());
        Assert.HasCount(2, result.Attempts);
        var bad = await updater.FetchAsync(["http://insecure.example/commands.txt"]);
        Assert.IsFalse(bad.Success);
        StringAssert.Contains(bad.Error, "HTTPS");
    }

    private sealed class DelegateHandler(Func<HttpRequestMessage, CancellationToken, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(handler(request, cancellationToken));
    }

    [TestMethod]
    public void Trigger_engine_supports_new_actions_scope_delay_and_stop_processing()
    {
        var rule = new TriggerRule
        {
            Id = "r1", Name = "r", Pattern = "ready", HostId = "h1",
            Actions =
            [
                new TriggerAction { Kind = TriggerActionKind.RunCommand, Text = "echo ok", DelayMs = 10 },
                new TriggerAction { Kind = TriggerActionKind.StopProcessing },
            ],
        };
        Assert.IsEmpty(TriggerValidator.Validate(rule));
        StringAssert.Contains(TriggerValidator.ActionLabel(TriggerActionKind.StopProcessing), "停止");
        var engine = new TriggerEngine([rule]);
        Assert.IsEmpty(engine.Process("s1", "ready", hostId: "h2"));
        var fired = engine.Process("s1", "ready", hostId: "h1");
        Assert.HasCount(2, fired);
        Assert.AreEqual(TriggerActionKind.RunCommand, fired[0].Action.Kind);
        Assert.AreEqual(TriggerActionKind.StopProcessing, fired[1].Action.Kind);
        var invalid = new TriggerRule { Name = "bad", Pattern = "x", Actions = [new TriggerAction { Kind = TriggerActionKind.RunCommand, Text = "x", DelayMs = 70000 }] };
        Assert.IsNotEmpty(TriggerValidator.Validate(invalid));
    }

    [TestMethod]
    public void Mottyrec_legacy_binary_recording_decodes_and_rejects_corrupt_files()
    {
        var dir = TempDir("attoy-s4-mottyrec");
        try
        {
            var bytes = new List<byte>();
            bytes.AddRange("GOPREC\r\n"u8.ToArray());
            bytes.AddRange(BitConverter.GetBytes((ushort)1));
            bytes.AddRange(BitConverter.GetBytes((ushort)0));
            bytes.AddRange(BitConverter.GetBytes((uint)1));
            bytes.AddRange(BitConverter.GetBytes((ulong)1_500_000));
            bytes.Add(2);
            bytes.AddRange(new byte[] { 0, 0, 0 });
            bytes.AddRange(BitConverter.GetBytes((uint)3));
            bytes.AddRange("abc"u8.ToArray());
            var path = Path.Combine(dir, "sample.mottyrec");
            File.WriteAllBytes(path, bytes.ToArray());
            var recording = AsciicastPlayer.Load(path);
            Assert.HasCount(1, recording.Events);
            Assert.AreEqual(1.5, recording.Events[0].Time, 0.001);
            Assert.AreEqual("o", recording.Events[0].Type);
            Assert.AreEqual("abc", recording.Events[0].Data);
            Assert.AreEqual(80, recording.Width);

            var corrupt = bytes.Concat(new byte[] { 0 }).ToArray();
            var badPath = Path.Combine(dir, "bad.mottyrec");
            File.WriteAllBytes(badPath, corrupt);
            Assert.ThrowsExactly<InvalidDataException>(() => AsciicastPlayer.Load(badPath));
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [TestMethod]
    public void Editor_adds_language_detection_extended_folding_new_formatters_conflict_merge_and_image_zoom()
    {
        Assert.AreEqual("csharp", EditorLanguageCatalog.Detect("Program.cs"));
        Assert.AreEqual("yaml", EditorLanguageCatalog.Detect("config.yaml"));
        Assert.AreEqual("markup", EditorLanguageCatalog.Detect("view.axaml"));
        Assert.AreEqual("SQL", EditorLanguageCatalog.Label("sql"));
        var extended = EditorTextOperations.FindExtendedFoldRanges("/* a\nb */\n#region X\ncode\n#endregion\n");
        Assert.IsTrue(extended.Any(r => r.StartLine == 1 && r.EndLine == 2));
        Assert.IsTrue(extended.Any(r => r.StartLine == 3 && r.EndLine == 5));
        var yaml = "root:\n  child:\n    value: 1\n";
        Assert.IsTrue(EditorTextOperations.TryFormatYaml(yaml.Replace(":  ", ":"), out var yamlOut, out _));
        StringAssert.Contains(yamlOut, "  child:");
        Assert.IsFalse(EditorTextOperations.TryFormatYaml("root:\n\tbad: 1\n", out _, out var yamlError));
        StringAssert.Contains(yamlError, "Tab");
        Assert.IsTrue(EditorTextOperations.TryFormatToml("a=1\n# c\n", out var toml, out _));
        StringAssert.Contains(toml, "a = 1");
        Assert.IsTrue(EditorTextOperations.TryFormatCss("a{color:red;}", out var css, out _));
        StringAssert.Contains(css, "color: red;");
        Assert.IsTrue(EditorTextOperations.TryFormatSql("select 1;\n\n\n\n", out var sql, out _));
        Assert.AreEqual("SELECT 1;", sql.Trim());
        Assert.IsFalse(EditorTextOperations.TryFormatCss("a{", out _, out var cssError));
        StringAssert.Contains(cssError, "花括号");

        const string conflict = "<<<<<<< HEAD\nleft\n=======\nright\n>>>>>>> branch\n";
        Assert.IsTrue(ConflictMergeService.HasConflicts(conflict));
        Assert.AreEqual("left\n", ConflictMergeService.Resolve(conflict, ConflictMergeChoice.KeepLeft));
        Assert.AreEqual("right\n", ConflictMergeService.Resolve(conflict, ConflictMergeChoice.KeepRight));
        Assert.AreEqual("left\nright\n", ConflictMergeService.Resolve(conflict, ConflictMergeChoice.KeepBoth));
        Assert.AreEqual("SQLite 数据库", TextFileCodec.DetectUnsupportedKind("SQLite format 3\0"u8.ToArray()));
        Assert.AreEqual("PDF 文档", TextFileCodec.DetectUnsupportedKind("%PDF-1.7"u8.ToArray()));

        var zoom = new ImagePreviewViewModel(new LocalFileBackend(), new FileEntry("x.png", "/tmp/x.png", 0, FileEntryKind.File, "", null));
        zoom.SetZoom(99);
        Assert.AreEqual(8.0, zoom.Zoom);
        zoom.SetZoom(0.01);
        Assert.AreEqual(0.25, zoom.Zoom);
        zoom.ResetZoomCommand.Execute(null);
        Assert.AreEqual(1.0, zoom.Zoom);
    }

    [TestMethod]
    public void Markdown_preview_find_replace_updates_memory_document_and_tracks_changes()
    {
        var vm = new MarkdownPreviewViewModel("doc.md", "alpha alpha\n\n- alpha");
        vm.SearchQuery = "alpha";
        Assert.AreEqual(3, vm.SearchMatchCount);
        vm.ReplaceText = "beta";
        Assert.IsTrue(vm.ReplaceCurrent());
        Assert.IsTrue(vm.HasChanges);
        StringAssert.Contains(vm.MarkdownText, "beta");
        Assert.AreEqual(2, vm.SearchMatchCount);
        var replaced = vm.ReplaceAllMatches();
        Assert.AreEqual(2, replaced);
        Assert.AreEqual("beta beta\n\n- beta", vm.MarkdownText);
        vm.SearchQuery = "missing";
        Assert.IsFalse(vm.ReplaceCurrent());
    }

    [TestMethod]
    public async Task Ai_note_context_upload_service_inbox_host_limit_and_cli_model_catalog_work()
    {
        var dir = TempDir("attoy-s4-ai");
        try
        {
            using var store = ConfigStore.Open(Path.Combine(dir, "config.db"));
            var change = new Change { Writer = "test" };
            change.Put.Add(new RecordEntry
            {
                Kind = RecordKinds.Note, Id = "n1",
                Payload = JsonSerializer.SerializeToUtf8Bytes(new { title = "Runbook", content = "restart nginx with password=secret" }),
            });
            store.Commit(change);
            var context = AiNoteContextProvider.BuildContext(store, "please use @note:Runbook");
            StringAssert.Contains(context, "restart nginx");
            Assert.DoesNotContain("password=secret", context);
            StringAssert.Contains(context, "password=***");

            var cache = Path.Combine(dir, "remote");
            Directory.CreateDirectory(cache);
            var backend = new LocalFileBackend();
            var upload = new AiHostUploadService();
            var source = Path.Combine(dir, "report.txt");
            await File.WriteAllTextAsync(source, "hello upload");
            var plan = upload.Plan([("report.txt", new FileInfo(source).Length)]);
            Assert.HasCount(1, plan);
            StringAssert.StartsWith(plan[0].Name, "report.txt");
            StringAssert.StartsWith(plan[0].TempId, AiHostUploadService.TempPrefix);
            var uploaded = await upload.UploadAsync(plan, new Dictionary<string, string> { [plan[0].TempId] = source }, backend, cache, false);
            Assert.AreEqual("report.txt", uploaded.Single());
            Assert.AreEqual("hello upload", await File.ReadAllTextAsync(Path.Combine(cache, plan[0].RemoteName)));
            await ThrowsAsync<IOException>(() => upload.UploadAsync(plan, new Dictionary<string, string> { [plan[0].TempId] = source }, backend, cache, false));
            Assert.ThrowsExactly<ArgumentException>(() => upload.Plan([("..\\bad.txt", 10)]));

            var vault = VaultStore.OpenOrCreate(Path.Combine(dir, "vault.json"), new MemoryKeyStore());
            var catalog = new AiProviderCatalog(store);
            var provider = catalog.Add(new AiProvider { Name = "m", Endpoint = "https://ai.example/v1", Model = "m" });
            vault.SetSecret(provider.ApiKeyVaultName, "sk");
            var settings = new SettingsService(store);
            settings.Set("ai_max_hosts", 2);
            var client = new InstantClient();
            var conversations = new AiConversationStore(Path.Combine(dir, "conv.json"));
            var vm = new AiAssistantViewModel(catalog, vault, client, settings: settings, conversations: conversations, recordStore: store);
            Assert.AreEqual(2, vm.MaxMentionCount);
            vm.InputText = "first queued";
            vm.InterjectCommand.Execute(null);
            await Task.Delay(100);
            Assert.HasCount(2, vm.Messages);
            vm.InputText = "queued follow-up";
            vm.InterjectCommand.Execute(null);
            await Task.Delay(100);
            Assert.HasCount(4, vm.Messages);
            var request = vm.BuildRequestMessages("use @note:Runbook");
            Assert.IsTrue(request.Any(m => m.Role == "system" && m.Content.Contains("restart nginx")));
            Assert.IsTrue(vm.RevokeSessionApprovalsCommand.CanExecute(null));

            Assert.IsTrue(AiCliModelCatalog.KnownModels("codex").Contains("gpt-5"));
            CollectionAssert.AreEqual(new[] { "m1", "m2" }, AiCliModelCatalog.ParseModelOutput("m1\nm2\nm1").ToList());
            Assert.IsTrue(AiCliModelCatalog.MergeWithKnown("unknown", ["custom"]).Contains("custom"));
            Assert.IsTrue(AiCliModelCatalog.ParseModelOutput("""[{"id":"a"},{"id":"b"}]""").Contains("a"));
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    private sealed class InstantClient : IAiProviderClient
    {
        public Task<AiChatResponse> CompleteAsync(AiProvider provider, string? apiKey, IReadOnlyList<AiChatMessage> messages,
            IReadOnlyList<AiToolDefinition>? tools = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AiChatResponse("ok", 1, 1));
    }

    private static async Task<T> ThrowsAsync<T>(Func<Task> action) where T : Exception
    {
        try { await action(); }
        catch (T ex) { return ex; }
        catch (Exception ex) { Assert.Fail($"Expected {typeof(T).Name} but got {ex.GetType().Name}: {ex.Message}"); }
        Assert.Fail($"Expected {typeof(T).Name} but no exception");
        throw new InvalidOperationException();
    }

    [TestMethod]
    public async Task New_importers_parse_fixture_formats_xts_and_warn_about_secrets()
    {
        var dir = TempDir("attoy-s4-importers");
        try
        {
            var service = new HostImportService(new HostCatalog(ConfigStore.Open(Path.Combine(dir, "config.db"))));
            foreach (var id in new[] { "securecrt", "finalshell", "xterminal", "xpipe", "uniterm", "netcatty", "rdm", "mremoteng" })
                Assert.IsNotNull(service.FindImporter(id), id);

            var scrt = Path.Combine(dir, "session.ini");
            await File.WriteAllTextAsync(scrt, "Hostname=scrt.example\nPort=2222\nUsername=alice\nProtocol Name=SSH2\n");
            var scrtParsed = service.Parse("securecrt", scrt);
            Assert.AreEqual("scrt.example", scrtParsed.Entries.Single().Host.Address);
            Assert.AreEqual(2222, scrtParsed.Entries.Single().Host.Port);

            var finalshell = Path.Combine(dir, "config.json");
            await File.WriteAllTextAsync(finalshell, """{"ssh":[{"name":"fs","host":"fs.example","port":2200,"user":"bob"}]}""");
            Assert.AreEqual("fs.example", service.Parse("finalshell", finalshell).Entries.Single().Host.Address);

            var xterm = Path.Combine(dir, "xterm.json");
            await File.WriteAllTextAsync(xterm, """[{"name":"xt","host":"xt.example","port":22,"user":"u"}]""");
            Assert.AreEqual("xt.example", service.Parse("xterminal", xterm).Entries.Single().Host.Address);

            var xpipe = Path.Combine(dir, "connections.yml");
            await File.WriteAllTextAsync(xpipe, "- name: xp\n  host: xp.example\n  user: carol\n  port: 2022\n");
            Assert.AreEqual("xp.example", service.Parse("xpipe", xpipe).Entries.Single().Host.Address);

            var netcatty = Path.Combine(dir, "netcatty.json");
            await File.WriteAllTextAsync(netcatty, """[{"name":"nc","host":"nc.example","port":22,"user":"dave","password":"plain"}]""");
            var netParsed = service.Parse("netcatty", netcatty);
            Assert.AreEqual("nc.example", netParsed.Entries.Single().Host.Address);
            Assert.IsTrue(netParsed.Warnings.Any(w => w.Contains("明文密码", StringComparison.Ordinal)));

            var uniterm = Path.Combine(dir, "uniterm.json");
            await File.WriteAllTextAsync(uniterm, """{"encrypted":true,"data":"xxxx"}""");
            var uniParsed = service.Parse("uniterm", uniterm);
            Assert.IsEmpty(uniParsed.Entries);
            Assert.IsTrue(uniParsed.Warnings.Any(w => w.Contains("加密", StringComparison.Ordinal)));

            var rdm = Path.Combine(dir, "rdm.xml");
            await File.WriteAllTextAsync(rdm, "<Connections><Entry Name=\"rdm\" Hostname=\"rdm.example\" Port=\"2201\" Username=\"eve\" ConnectionType=\"SSH\" /></Connections>");
            Assert.AreEqual("rdm.example", service.Parse("rdm", rdm).Entries.Single().Host.Address);

            var mremote = Path.Combine(dir, "confCons.xml");
            await File.WriteAllTextAsync(mremote, "<Connections><Node Name=\"mr\" Hostname=\"mr.example\" Port=\"22\" Username=\"frank\" Protocol=\"SSH2\" /><Node Name=\"rdp\" Hostname=\"w.example\" Protocol=\"RDP\" /></Connections>");
            var mrParsed = service.Parse("mremoteng", mremote);
            Assert.AreEqual("mr.example", mrParsed.Entries.Single().Host.Address);
            Assert.IsTrue(mrParsed.Warnings.Any(w => w.Contains("桌面协议", StringComparison.Ordinal)));

            var xts = Path.Combine(dir, "sessions.xts");
            using (var zip = ZipFile.Open(xts, ZipArchiveMode.Create))
            {
                var entry = zip.CreateEntry("one.xsh");
                await using var writer = new StreamWriter(entry.Open());
                await writer.WriteAsync("[CONNECTION]\nHost=xts.example\nPort=22\nProtocol=SSH\n");
            }
            var xtsParsed = service.Parse("xshell", xts);
            Assert.AreEqual("xts.example", xtsParsed.Entries.Single().Host.Address);
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [TestMethod]
    public void Security_privacy_mask_log_retention_recent_errors_and_log_bundle_zip()
    {
        Assert.AreEqual("a••d", PrivacyMasking.Mask("abcd"));
        var dir = TempDir("attoy-s4-sec");
        try
        {
            var oldLog = Path.Combine(dir, "old.log");
            var newLog = Path.Combine(dir, "new.log");
            File.WriteAllText(oldLog, "old");
            File.WriteAllText(newLog, "new");
            File.SetLastWriteTimeUtc(oldLog, DateTime.UtcNow.AddDays(-40));
            Assert.AreEqual(1, LogRetentionService.Prune(dir, 30));
            Assert.IsFalse(File.Exists(oldLog));
            Assert.IsTrue(File.Exists(newLog));
            Assert.AreEqual(0, LogRetentionService.Prune(dir, 0));

            AppLog.Error("test", "token=supersecret failed");
            Assert.IsTrue(AppLog.RecentErrors.Any(e => e.Contains("token=***", StringComparison.Ordinal)));
            Assert.IsFalse(AppLog.RecentErrors.Any(e => e.Contains("supersecret", StringComparison.Ordinal)));

            var zipPath = Path.Combine(dir, "logs.zip");
            LogBundleService.ExportZip(dir, "diagnostics report", zipPath);
            using var archive = ZipFile.OpenRead(zipPath);
            Assert.IsTrue(archive.Entries.Any(e => e.FullName == "diagnostics.txt"));
            Assert.IsTrue(archive.Entries.Any(e => e.FullName.StartsWith("logs/", StringComparison.Ordinal)));
            Assert.IsTrue(File.Exists(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "docs", "security.md")) ||
                          File.Exists(Path.Combine(Environment.CurrentDirectory, "docs", "security.md")));
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [TestMethod]
    public void Rdp_spike_probe_parses_urls_pins_and_probes_cli()
    {
        Assert.IsTrue(RdpSpikeProbe.TryParseTarget("rdp://alice@rdp.example:3390?shell=cmd.exe&resolution=1280x720", out var target, out _));
        Assert.AreEqual("alice", target.User);
        Assert.AreEqual("rdp.example", target.Host);
        Assert.AreEqual(3390, target.Port);
        Assert.AreEqual("cmd.exe", target.Shell);
        Assert.AreEqual(1280, target.Width);
        Assert.AreEqual(720, target.Height);
        Assert.IsTrue(RdpSpikeProbe.TryParseTarget("rdp+ssh://host.example?size=1280x800", out var sshTarget, out _));
        Assert.IsTrue(sshTarget.ThroughSsh);
        Assert.IsFalse(RdpSpikeProbe.TryParseTarget("rdp://host.example", out _, out var error));
        StringAssert.Contains(error, "user@host");
        Assert.IsFalse(RdpSpikeProbe.TryParseTarget("rdp://a@h?resolution=1280x720&size=1280x800", out _, out _));
        Assert.IsFalse(RdpSpikeProbe.TryParseTarget("rdp://a@h?shell=bad%0Avalue", out _, out _));
        Assert.IsFalse(RdpSpikeProbe.TryParseTarget("rdp://a@h?unknown=1", out _, out _));

        var pin = RdpSpikeProbe.NormalizeCertificatePin(new string('a', 64));
        Assert.AreEqual("AA:AA:AA:AA:AA:AA:AA:AA:AA:AA:AA:AA:AA:AA:AA:AA:AA:AA:AA:AA:AA:AA:AA:AA:AA:AA:AA:AA:AA:AA:AA:AA", pin);
        Assert.AreEqual(64, RdpSpikeProbe.ComputeSha256Pin("cert"u8.ToArray()).Replace(":", string.Empty).Length);
        Assert.ThrowsExactly<ArgumentException>(() => RdpSpikeProbe.NormalizeCertificatePin("abc"));

        var dir = TempDir("attoy-s4-rdp");
        try
        {
            File.WriteAllText(Path.Combine(dir, OperatingSystem.IsWindows() ? "xfreerdp.exe" : "xfreerdp"), "fake");
            var probe = RdpSpikeProbe.ProbeEnvironment(dir);
            Assert.IsTrue(probe.FreeRdpCliFound);
            StringAssert.Contains(probe.MatrixSummary, "FreeRDP");
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [TestMethod]
    public void Snippet_sort_order_background_and_catalog_reorder_and_settings_security_fields()
    {
        var dir = TempDir("attoy-s4-snippet");
        try
        {
            using var store = ConfigStore.Open(Path.Combine(dir, "config.db"));
            var catalog = new SnippetCatalog(store);
            var a = catalog.Add(new Snippet { Name = "A", Command = "echo a" });
            var b = catalog.Add(new Snippet { Name = "B", Command = "echo b", Background = true });
            Assert.IsGreaterThan(0, a.SortOrder);
            Assert.IsGreaterThan(a.SortOrder, b.SortOrder);
            Assert.IsTrue(catalog.Reorder([b.Id, a.Id]));
            var list = catalog.List();
            Assert.AreEqual(b.Id, list[0].Id);
            Assert.AreEqual(a.Id, list[1].Id);
            Assert.IsTrue(catalog.Get(b.Id)!.Background);
            var page = new SnippetsPageViewModel(catalog);
            page.SelectedSnippet = page.Snippets.First(s => s.Id == a.Id);
            page.MoveSelectedUpCommand.Execute(null);
            Assert.AreEqual(a.Id, page.Snippets[0].Id);

            var settings = new SettingsService(store);
            var vm = new SettingsPageViewModel(settings, _ => { });
            vm.About.PrivacyMask = true;
            Assert.IsTrue(settings.GetBool("privacy_mask"));
            vm.About.LogRetentionDaysText = "7";
            Assert.AreEqual(7, settings.GetInt("log_retention_days"));
            vm.About.LogRetentionDaysText = "99999";
            StringAssert.Contains(vm.StatusMessage ?? string.Empty, "日志保留");
            Assert.IsTrue(vm.About.ReleaseNotes.Contains("Attoy", StringComparison.Ordinal));

            var logZip = Path.Combine(dir, "bundle.zip");
            vm.About.ExportLogBundle(logZip, "diag");
            Assert.IsTrue(File.Exists(logZip));
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }
}
