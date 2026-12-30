using System.Text;
using Attoy.Ai;
using Attoy.App.Controls;
using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.App.Views;
using Attoy.Core.Hosts;
using Attoy.Core.Settings;
using Attoy.Core.Triggers;
using Attoy.Import;
using Attoy.Infrastructure.Storage;
using Attoy.Security;
using Attoy.Terminal;

namespace Attoy.Tests.App;

[TestClass]
public sealed class S4AuditClosureTests
{
    private string _dir = null!;
    private ConfigStore _store = null!;
    private SettingsService _settings = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-s4-audit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _store = ConfigStore.Open(Path.Combine(_dir, "config.db"));
        _settings = new SettingsService(_store);
    }

    [TestCleanup]
    public void Cleanup()
    {
        _store.Dispose();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static string FindRepositoryRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "Attoy.slnx"))) return current.FullName;
            current = current.Parent;
        }
        return AppContext.BaseDirectory;
    }

    private sealed class ProbeSession : TerminalSessionViewModel
    {
        public ProbeSession(TerminalPreferences? prefs = null) : base(prefs ?? TerminalPreferences.Default) { }
        public override string Title => "Probe";
        public override string Subtitle => "fake";
        protected override bool SupportsPredictiveEcho => true;
        public void Track(string text) => TrackInput(Encoding.UTF8.GetBytes(text));
        public void Receive(string text) => FeedAndRedraw(Encoding.UTF8.GetBytes(text));
        public override Task StartAsync() => Task.CompletedTask;
        public override Task SendInputAsync(byte[] data) => Task.CompletedTask;
        public override void Resize(int columns, int rows) { }
        public override void Close() { }
    }

    [TestMethod]
    public void Terminal_fallback_blocks_predictive_echo_and_inline_completion_are_wired()
    {
        var prefs = new TerminalPreferences(13, "", 5000, false, false, "ask", PredictiveEcho: true);
        var session = new ProbeSession(prefs);
        session.InlineCompleter = line => line == "git" ? " status" : string.Empty;
        session.Track("git");
        Assert.AreEqual(" status", session.InlineSuggestion);
        Assert.AreEqual("git", session.PredictedText);
        session.Receive("git");
        Assert.AreEqual(string.Empty, session.PredictedText);
        session.Track("\r");
        session.Receive("usage\r\n");
        session.Track("pwd\r");
        Assert.IsTrue(session.HasCommandBlocks);
        var block = session.GetCommandBlockText(0);
        Assert.IsNotNull(block);
        Assert.AreEqual("git", block!.Value.Command);
        StringAssert.Contains(block.Value.Output, "usage");

        var osc = new ProbeSession();
        osc.Track("echo x\r");
        osc.Receive("\u001b]133;C\u0007echo x\r\nx\r\n\u001b]133;D;0\u0007");
        Assert.HasCount(1, osc.CommandBlocks);
        Assert.AreEqual("echo x", osc.CommandBlocks[0].Command);
        var control = new TerminalControl
        {
            Ligatures = false,
            CursorTrail = "smooth",
            InlineSuggestion = "suffix",
            PredictedText = "typed",
        };
        Assert.IsFalse(control.Ligatures);
        Assert.AreEqual("smooth", control.CursorTrail);
        Assert.AreEqual("suffix", control.InlineSuggestion);
        Assert.AreEqual("typed", control.PredictedText);
    }

    [TestMethod]
    public void Session_log_redaction_command_catalog_store_and_quote_ui_are_wired()
    {
        var redacted = SessionLogRedactor.Redact("mysql -p --password=secret token=abc https://user:pass@example.com");
        Assert.DoesNotContain("secret", redacted);
        Assert.DoesNotContain("abc", redacted);
        Assert.DoesNotContain("pass@", redacted);
        StringAssert.Contains(redacted, "password=***");
        var path = CommandCatalogStore.PathFor(_dir);
        CommandCatalogStore.Save(path, ["ls -la", "git status", "bad\u0001line", "ls -la"]);
        CollectionAssert.AreEqual(new[] { "ls -la", "git status" }, CommandCatalogStore.Load(path).ToList());

        var vm = new SettingsPageViewModel(_settings, _ => { }) { DataDirectory = _dir };
        vm.CommandCatalog.CommandCatalogUrl = "https://example.test/commands.txt";
        Assert.AreEqual("https://example.test/commands.txt", _settings.GetString("command_catalog_url"));
        vm.CommandCatalog.CommandCatalogUrl = "http://insecure.test/commands.txt";
        vm.CommandCatalog.UpdateCommandCatalogCommand.Execute(null);
        StringAssert.Contains(vm.CommandCatalog.CommandCatalogStatusMessage, "失败");
        StringAssert.Contains(vm.CommandCatalog.CommandCatalogStatusMessage, "HTTPS");
    }

    [TestMethod]
    public void Vertical_tabs_auto_collapse_toolbar_preferences_and_side_panel_content_are_real()
    {
        var workspace = new TerminalWorkspaceViewModel(settings: _settings);
        workspace.ApplyTabSettings(12, false, "rename", "vertical");
        workspace.AutoCollapseVerticalTabs = true;
        Assert.IsTrue(workspace.IsVerticalTabStripCollapsed);
        Assert.AreEqual(36, workspace.EffectiveVerticalTabStripWidth);
        workspace.SetVerticalTabHover(true);
        Assert.IsFalse(workspace.IsVerticalTabStripCollapsed);
        Assert.AreEqual(200, workspace.EffectiveVerticalTabStripWidth);
        workspace.SetVerticalTabHover(false);
        Assert.IsTrue(workspace.IsVerticalTabStripCollapsed);
        workspace.SelectedToolbarIconSize = "large";
        workspace.SelectedTerminalToolbarPosition = "left";
        Assert.AreEqual("large", workspace.Toolbar.IconSize);
        Assert.AreEqual("left", workspace.Toolbar.TerminalToolbarPosition);

        var controller = new SidePanelController(_settings);
        var actions = new List<string>();
        controller.ActionRequested += (id, _) => actions.Add(id);
        controller.Open("files", "left");
        Assert.DoesNotContain("files", actions);
        controller.Detach("files");
        controller.Redock("files");
        Assert.HasCount(2, actions);
        controller.SwapSide("files");
        controller.Close("files");

        var services = new AppServices(_store, _settings, new HostCatalog(_store), _dir);
        using var main = new MainWindowViewModel(services, ownsSessionState: false);
        main.ToggleSidePanelCommand.Execute("files");
        Assert.IsInstanceOfType<FilePanelViewModel>(main.SidePanelContent);
        Assert.IsFalse(main.HasSidePanelLeft);
        main.SwapSidePanelSideCommand.Execute(null);
        Assert.IsTrue(main.HasSidePanelLeft);
        main.NarrowSidePanelCommand.Execute(null);
        Assert.AreEqual(300, main.ActiveSidePanelWidth);
        main.WidenSidePanelCommand.Execute(null);
        Assert.AreEqual(360, main.ActiveSidePanelWidth);
        main.ToggleSidePanelCommand.Execute("hosts");
        Assert.IsInstanceOfType<HostsPageViewModel>(main.SidePanelContent);
        main.ToggleSidePanelCommand.Execute("session-logs");
        Assert.IsInstanceOfType<SessionLogsPageViewModel>(main.SidePanelContent);
        main.ToggleSidePanelCommand.Execute("monitor");
        Assert.IsInstanceOfType<MonitorPageViewModel>(main.SidePanelContent);
        main.ToggleSidePanelCommand.Execute("transfer");
        Assert.IsInstanceOfType<TransferCenterViewModel>(main.SidePanelContent);
        main.ToggleSidePanelCommand.Execute("ai");
        Assert.IsInstanceOfType<AiAssistantViewModel>(main.SidePanelContent);
    }

    [TestMethod]
    public void Ai_cli_model_discovery_parses_dynamic_output_and_plans_reasoning_effort()
    {
        CollectionAssert.AreEqual(new[] { "vendor/chat-one", "vendor/chat-two" },
            AiCliModelService.Parse("opencode", "vendor/chat-one\nvendor/chat-two\nvendor/chat-one\n").ToList());
        CollectionAssert.AreEqual(new[] { "chat-one", "vendor/chat-two" },
            AiCliModelService.Parse("qoder", "MODEL\nchat-one\nCustom chat (vendor/chat-two)\n").ToList());
        CollectionAssert.AreEqual(new[] { "chat-one", "chat-two" },
            AiCliModelService.Parse("claude-code", "{\"type\":\"control_response\",\"response\":{\"request_id\":\"attoy-models\",\"subtype\":\"success\",\"response\":{\"models\":[{\"value\":\"chat-one\"},{\"value\":\"chat-two\"},{\"value\":\"chat-one\"}]}}}\n").ToList());
        CollectionAssert.AreEqual(new[] { "chat-one", "chat-two" },
            AiCliModelService.Parse("codebuddy", "{\"type\":\"control_response\",\"response\":{\"request_id\":\"attoy-models\",\"subtype\":\"success\",\"response\":{\"models\":[{\"id\":\"chat-one\"},{\"id\":\"chat-two\"}]}}}\n").ToList());
        CollectionAssert.AreEqual(new[] { "vendor/chat-one" },
            AiCliModelService.Parse("pi", "{\"type\":\"response\",\"id\":\"attoy-models\",\"success\":true,\"data\":{\"models\":[{\"provider\":\"vendor\",\"id\":\"chat-one\"}]}}\n").ToList());
        CollectionAssert.AreEqual(new[] { "gpt-one", "gpt-two" },
            AiCliModelService.Parse("codex", "{\"id\":2,\"result\":{\"data\":[{\"model\":\"gpt-one\"},{\"model\":\"gpt-two\"},{\"model\":\"hidden\",\"hidden\":true}]}}\n").ToList());
        CollectionAssert.AreEqual(new[] { "chat-one", "chat-two" },
            AiCliModelService.Parse("antigravity", "{\"command\":{\"name\":\"models\",\"data\":{\"models\":[{\"id\":\"chat-one\"},{\"id\":\"chat-two\"}]}}}\n").ToList());

        AiCliProcessRequest? captured = null;
        var discovered = AiCliModelService.DiscoverAsync("opencode", "/bin/fake", TimeSpan.FromSeconds(2),
            runner: (request, _) => { captured = request; return Task.FromResult((0, "vendor/one\nvendor/two\n")); }).GetAwaiter().GetResult();
        Assert.IsTrue(discovered.FromCli);
        CollectionAssert.AreEqual(new[] { "default", "vendor/one", "vendor/two" }, discovered.Models.ToList());
        Assert.AreEqual("models", captured!.Arguments[0]);

        var workspace = Path.Combine(_dir, "planner");
        Directory.CreateDirectory(workspace);
        try
        {
            var plan = AiCliLaunchPlanner.Plan(new AiCliLaunchRequest
            {
                AdapterId = "claude-code", ExecutablePath = "/usr/bin/true", WorkspaceRoot = workspace,
                Prompt = "hi", ReasoningEffort = "high", HomeDirectory = _dir,
            });
            Assert.IsTrue(plan.Arguments.Contains("--effort"));
            Assert.AreEqual("high", plan.Arguments[plan.Arguments.ToList().IndexOf("--effort") + 1]);
        }
        finally
        {
            try { Directory.Delete(workspace, true); } catch (IOException) { }
        }
    }

    [TestMethod]
    public async Task Ai_host_upload_plans_confirmable_atomic_uploads_without_overwrite()
    {
        var source = Path.Combine(_dir, "note.txt");
        await File.WriteAllTextAsync(source, "hello");
        var remote = Path.Combine(_dir, "remote");
        var service = new AiHostUploadService();
        var plan = service.Plan([("note.txt", 5)]);
        Assert.HasCount(1, plan);
        Assert.IsTrue(plan[0].TempId.StartsWith(AiHostUploadService.TempPrefix, StringComparison.Ordinal));
        Assert.AreEqual("note.txt", plan[0].Name);
        var backend = new LocalFileBackend();
        var paths = new Dictionary<string, string> { [plan[0].TempId] = source };
        var uploaded = await service.UploadAsync(plan, paths, backend, remote, allowOverwrite: false);
        Assert.AreEqual("note.txt", uploaded[0]);
        Assert.AreEqual("hello", await File.ReadAllTextAsync(Path.Combine(remote, "note.txt")));
        await Assert.ThrowsExactlyAsync<IOException>(() => service.UploadAsync(plan, paths, backend, remote, allowOverwrite: false));
        Assert.ThrowsExactly<ArgumentException>(() => service.Plan([("../evil.txt", 1)]));
        Assert.ThrowsExactly<ArgumentException>(() => service.Plan([("big.bin", AiHostUploadService.MaxFileBytes + 1)]));

        var vm = new AiAssistantViewModel(new AiProviderCatalog(_store), null, new ProbeAiClient());
        var item = new AiAttachmentItem(new AiAttachment("note.txt", "text/plain", false, 5, "hello"));
        var received = false;
        vm.UploadToHostHandler = attachment => { received = attachment.Name == "note.txt"; return Task.FromResult<string?>(null); };
        await vm.UploadAttachmentToHostAsync(item);
        Assert.IsTrue(received);
        StringAssert.Contains(vm.StatusMessage, "取消");
    }

    private sealed class ProbeAiClient : IAiProviderClient
    {
        public Task<AiChatResponse> CompleteAsync(AiProvider provider, string? apiKey, IReadOnlyList<AiChatMessage> messages,
            IReadOnlyList<AiToolDefinition>? tools = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AiChatResponse("ok", 1, 1));
    }

    [TestMethod]
    public async Task Sql_css_folders_conflict_resolution_and_retry_save_are_real()
    {
        Assert.IsTrue(EditorTextOperations.TryFormatSql("select a, 'it''s' from users where x = 1 and y = 2 order by a desc;", out var sql, out _));
        StringAssert.Contains(sql, "SELECT a, 'it''s'");
        StringAssert.Contains(sql, "\nFROM users");
        StringAssert.Contains(sql, "\nWHERE x = 1");
        StringAssert.Contains(sql, "\n  AND y = 2");
        StringAssert.Contains(sql, "ORDER BY a DESC;");
        Assert.IsFalse(EditorTextOperations.TryFormatSql("select 'unterminated", out _, out var sqlError));
        StringAssert.Contains(sqlError, "SQL");
        Assert.IsFalse(EditorTextOperations.TryFormatSql("select (1", out _, out var parenError));
        StringAssert.Contains(parenError, "括号");
        Assert.IsTrue(EditorTextOperations.TryFormatCss("a{color:red;background:blue;}", out var css, out _));
        StringAssert.Contains(css, "color: red;");
        var yamlFolds = EditorTextOperations.FindIndentFoldRanges("root:\n  child: 1\nnext: 2\n", 2);
        Assert.IsTrue(yamlFolds.Any(r => r.StartLine == 1 && r.EndLine == 2));

        var file = Path.Combine(_dir, "conflict.txt");
        await File.WriteAllTextAsync(file, "<<<<<<< HEAD\nleft\n=======\nright\n>>>>>>> branch\n");
        var backend = new FlakyBackend();
        var vm = new FileEditorViewModel(backend, new FileEntry("conflict.txt", file, 0, FileEntryKind.File, "rw-r--r--", null));
        await vm.LoadAsync();
        Assert.IsTrue(vm.HasConflictMarkers);
        vm.ResolveConflictsRightCommand.Execute(null);
        Assert.AreEqual("right\n", vm.Text);
        Assert.IsFalse(vm.HasConflictMarkers);
        backend.FailUploads = true;
        await vm.SaveAsync();
        Assert.IsTrue(vm.CanRetrySave);
        StringAssert.Contains(vm.SaveRecoveryHint, "重试保存");
        backend.FailUploads = false;
        await vm.RetrySaveAsync();
        Assert.IsFalse(vm.CanRetrySave);
        Assert.AreEqual("right\n", await File.ReadAllTextAsync(file));
    }

    private sealed class FlakyBackend : IFileBackend
    {
        private readonly LocalFileBackend _inner = new();
        public bool FailUploads { get; set; }
        public bool IsRemote => true;
        public string Normalize(string path) => _inner.Normalize(path);
        public string Combine(string directory, string name) => _inner.Combine(directory, name);
        public string Parent(string path) => _inner.Parent(path);
        public Task<IReadOnlyList<FileEntry>> ListAsync(string path, CancellationToken cancellationToken = default) => _inner.ListAsync(path, cancellationToken);
        public Task<bool> ExistsAsync(string path, CancellationToken cancellationToken = default) => _inner.ExistsAsync(path, cancellationToken);
        public Task CreateDirectoryAsync(string path, CancellationToken cancellationToken = default) => _inner.CreateDirectoryAsync(path, cancellationToken);
        public Task RenameAsync(string path, string newName, bool overwrite = false, CancellationToken cancellationToken = default) => _inner.RenameAsync(path, newName, overwrite, cancellationToken);
        public Task DeleteAsync(FileEntry entry, CancellationToken cancellationToken = default) => _inner.DeleteAsync(entry, cancellationToken);
        public Task UploadAsync(string localPath, string remotePath, Action<long>? progress, CancellationToken cancellationToken = default)
        {
            if (FailUploads) throw new IOException("remote disconnected");
            return _inner.UploadAsync(localPath, remotePath, progress, cancellationToken);
        }
        public Task DownloadAsync(string remotePath, string localPath, Action<long>? progress, CancellationToken cancellationToken = default) => _inner.DownloadAsync(remotePath, localPath, progress, cancellationToken);
    }

    [TestMethod]
    public async Task WindTerm_unlock_unitem_export_netcatty_passwords_flow_into_vault_only_after_confirmation()
    {
        const string windEmpty = "Ee0O/U90mT5Qe9H8k5AHgZsxQ64E0f2GlGxMfQKGGanWtqa5i3TMxOMs5R7Tv/hAxURUCG/Y/dPjd+HRi+/g5nJ4ZjdNEDt5u7xzsCp99LE=";
        const string windMaster = "xCSsthKpnyjEgvx1zOw2rU6noHJj5/EtRQj0+Z4incUd4D9Szbg+1/07c8Sf+IuiVDh7+GQ80spldkp3BHSui4RJyFZkZOaJYKg4gKwGqP0=";
        var windRoot = Path.Combine(_dir, "windterm");
        Directory.CreateDirectory(Path.Combine(windRoot, "terminal"));
        await File.WriteAllTextAsync(Path.Combine(windRoot, "user.config"), "{\"application.fingerprint\":\"fingerprint-1\",\"application.masterPassword\":true}");
        var windPath = Path.Combine(windRoot, "terminal", "user.sessions");
        await File.WriteAllTextAsync(windPath, "[{\"session.protocol\":\"SSH\",\"session.target\":\"fallback@example.com\",\"session.autoLogin\":\"" + windMaster + "\"}]");
        var wind = new WindTermImporter();
        Assert.IsTrue(wind.RequiresPassword(windPath));
        var locked = wind.Parse(windPath);
        Assert.HasCount(1, locked.Entries);
        Assert.IsNull(locked.Entries[0].PasswordCandidate);
        Assert.ThrowsExactly<InvalidDataException>(() => wind.ParseWithPassword(windPath, "wrong"));
        var unlocked = wind.ParseWithPassword(windPath, " master-secret ");
        Assert.AreEqual("deploy", unlocked.Entries[0].Host.User);
        Assert.AreEqual(" secret ", unlocked.Entries[0].PasswordCandidate);
        await File.WriteAllTextAsync(Path.Combine(windRoot, "user.config"), "{\"application.fingerprint\":\"fingerprint-1\",\"application.masterPassword\":false}");
        await File.WriteAllTextAsync(windPath, "[{\"session.protocol\":\"SSH\",\"session.target\":\"fallback@example.com\",\"session.autoLogin\":\"" + windEmpty + "\"}]");
        var emptyMaster = wind.Parse(windPath);
        Assert.AreEqual("deploy", emptyMaster.Entries[0].Host.User);
        Assert.AreEqual(" secret ", emptyMaster.Entries[0].PasswordCandidate);

        const string uniterm = """
        {"format":"uniterm","version":1,"encrypted":true,
         "kdf":{"algo":"pbkdf2-sha256","iterations":100000,"salt":"ABEiM0RVZneImaq7zN3u/w=="},
         "groups":[{"id":"g1","name":"Work"}],
         "connections":[
           {"id":"c1","name":"web","type":"ssh","host":"web.example","port":2222,"user":"ops","authType":"password","groupId":"g1",
            "password":"enc:v1:AAECAwQFBgcICQoL:yKQVbHSWbvYfopswKkSw2GND6c22MX9qwP+AeVY4b/qh",
            "totpSecret":"enc:v1:DA0ODxAREhMUFRYX:mmRw5Fs9Gy1J2Itad1IH0uLzE5mwiu49nCy6"},
           {"id":"c2","name":"desk","type":"rdp","host":"corp.example","port":3390,"user":"alice","rdpDomain":"CORP",
            "password":"enc:v1:GBkaGxwdHh8gISIj:ZFb+Ukp8WZAriVnOVUh/6/smoj4+5jkH95s="}
         ]}
        """;
        var utmPath = Path.Combine(_dir, "export.utm");
        await File.WriteAllTextAsync(utmPath, uniterm);
        var utm = new UniTermImporter();
        Assert.IsTrue(utm.RequiresPassword(utmPath));
        var utmLocked = utm.Parse(utmPath);
        Assert.HasCount(2, utmLocked.Entries);
        Assert.IsNull(utmLocked.Entries[0].PasswordCandidate);
        Assert.ThrowsExactly<InvalidDataException>(() => utm.ParseWithPassword(utmPath, "bad"));
        var utmUnlocked = utm.ParseWithPassword(utmPath, "export-pass");
        Assert.AreEqual("ssh-secret-密码", utmUnlocked.Entries[0].PasswordCandidate);
        Assert.AreEqual("Work", utmUnlocked.Entries[0].Host.Group);
        Assert.AreEqual("rdp-secret", utmUnlocked.Entries[1].PasswordCandidate);
        Assert.AreEqual(@"CORP\alice", utmUnlocked.Entries[1].Host.User);

        const string nc = "Groups,Label,Hostname/IP,Protocol,Port,Username,Password,KeyPath,Passphrase\n" +
                          "Project/Prod,Web,web.example.com,ssh,2222,deploy,hunter2,,,\n" +
                          "Project/Prod,DB,10.0.0.5,ssh,22,admin,,~/.ssh/id_ed25519,open sesame\n" +
                          ",Switch,sw.lab,telnet,2323,admin,telnet-pass,,,\n" +
                          ",Local,localhost,local,22,me,ignored,,,\n";
        var ncPath = Path.Combine(_dir, "hosts_export.csv");
        await File.WriteAllTextAsync(ncPath, nc);
        var ncImporter = new NetcattyImporter();
        var ncResult = ncImporter.Parse(ncPath);
        Assert.HasCount(3, ncResult.Entries);
        Assert.AreEqual("hunter2", ncResult.Entries.Single(e => e.Host.Label == "Web").PasswordCandidate);
        Assert.IsNull(ncResult.Entries.Single(e => e.Host.Label == "DB").PasswordCandidate);
        Assert.IsNull(ncResult.Entries.Single(e => e.Host.Label == "Switch").PasswordCandidate);
        Assert.AreEqual("Project/Prod", ncResult.Entries.Single(e => e.Host.Label == "Web").Host.Group);
        Assert.AreEqual("netcatty", HostsPageViewModel.DetectImporter(ncPath));
        Assert.AreEqual("uniterm", HostsPageViewModel.DetectImporter(utmPath));

        var hosts = new HostCatalog(_store);
        var service = new HostImportService(hosts);
        using (var otherStore = ConfigStore.Open(Path.Combine(_dir, "import-skip.db")))
        {
            var otherHosts = new HostCatalog(otherStore);
            var skippedService = new HostImportService(otherHosts);
            var skipped = skippedService.ImportWithPassword("netcatty", ncPath, confirmPlaintext: false);
            Assert.AreEqual(3, skipped.Added);
            Assert.IsNull(otherHosts.List().Single(h => h.Label == "Web").CredentialId);
        }
        var vaultSecrets = new Dictionary<string, string>(StringComparer.Ordinal);
        var imported = service.ImportWithPassword("netcatty", ncPath, confirmPlaintext: true, saveCredential: (host, password) =>
        {
            vaultSecrets[HostCredentialSecret.VaultName(host.Id)] = HostCredentialSecret.Serialize(new HostCredentialSecret(Password: password));
            return true;
        });
        Assert.AreEqual(3, imported.Added);
        Assert.AreEqual(1, imported.StoredCredentials);
        var webHost = hosts.List().Single(h => h.Label == "Web");
        Assert.AreEqual(HostCredentialSecret.VaultName(webHost.Id), webHost.CredentialId);
        Assert.AreEqual("hunter2", HostCredentialSecret.TryParse(vaultSecrets[webHost.CredentialId!])?.Password);
        Assert.IsFalse(hosts.List().Any(h => h.Notes.Contains("hunter2", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void I18n_resources_are_complete_and_support_runtime_language_switch()
    {
        var en = Localization.Keys("en");
        var cn = Localization.Keys("zh-CN");
        var tw = Localization.Keys("zh-TW");
        CollectionAssert.AreEquivalent(en.ToList(), cn.ToList());
        CollectionAssert.AreEquivalent(en.ToList(), tw.ToList());
        Assert.IsGreaterThanOrEqualTo(700, en.Count);
        Assert.AreEqual("Save", Localization.T("en", "common.save", "保存"));
        Assert.AreEqual("工作區", Localization.T("zh-TW", "workspaces.title", "工作区"));
        LocalizationManager.Instance.SetLanguage("en");
        Assert.AreEqual("Save", LocalizationManager.Instance["common.save"]);
        LocalizationManager.Instance.SetLanguage("zh-TW");
        Assert.AreEqual("儲存", LocalizationManager.Instance["common.save"]);
        LocalizationManager.Instance.SetLanguage("zh-CN");
        Assert.AreEqual("保存", LocalizationManager.Instance["common.save"]);

        var root = FindRepositoryRoot();
        var pocReadme = Path.Combine(root, "spikes", "rdp-poc", "README.md");
        Assert.IsTrue(File.Exists(pocReadme));
        StringAssert.Contains(File.ReadAllText(pocReadme), "POC_OK");
        Assert.IsTrue(File.Exists(Path.Combine(root, "spikes", "rdp-poc", "freerdp_client.c")));
        Assert.IsTrue(File.Exists(Path.Combine(root, "spikes", "rdp-poc", "internal", "rdpcore", "poc_freerdp_test.go")));
    }
}
