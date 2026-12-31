using System.Text;
using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.Core.Hosts;
using Attoy.Core.Identities;
using Attoy.Core.Records;
using Attoy.Core.Settings;
using Attoy.Infrastructure.Storage;
using Attoy.Security;

namespace Attoy.Tests.App;

[TestClass]
public sealed class IdentityAndAutofillTests
{
    private string _dir = null!;
    private ConfigStore _store = null!;
    private AppServices _services = null!;
    private VaultStore _vault = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-identity-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _store = ConfigStore.Open(Path.Combine(_dir, "config.db"));
        _vault = VaultStore.OpenOrCreate(Path.Combine(_dir, "vault.json"), new MemoryKeyStore());
        _services = new AppServices(_store, new SettingsService(_store), new HostCatalog(_store), _dir, _vault);
    }

    [TestCleanup]
    public void Cleanup()
    {
        _services.Dispose();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public void Identity_catalog_and_autofill_catalog_validate_crud()
    {
        var identities = new IdentityCatalog(_store);
        Assert.ThrowsExactly<IdentityValidationException>(() => identities.Add(new Identity { Name = "" }));
        var saved = identities.Add(new Identity { Name = " deploy ", Username = " deploy " });
        Assert.AreEqual("deploy", saved.Name);
        Assert.AreEqual(IdentityValidator.VaultSecretName(saved.Id), saved.VaultName);
        Assert.HasCount(1, identities.List());
        var updated = identities.Update(saved with { Username = "ops" }, identities.GetRevision(saved.Id)!);
        Assert.AreEqual("ops", identities.Get(updated.Id)!.Username);
        identities.Delete(saved.Id);
        Assert.IsEmpty(identities.List());

        var rules = new AutofillCatalog(_store);
        Assert.ThrowsExactly<AutofillValidationException>(() => rules.Add(new AutofillRule { Name = "x", Action = AutofillActionKind.Password }));
        Assert.ThrowsExactly<AutofillValidationException>(() => rules.Add(new AutofillRule { Name = "x", Action = AutofillActionKind.Text }));
        Assert.ThrowsExactly<AutofillValidationException>(() => rules.Add(new AutofillRule { Name = "x", IsRegex = true, Pattern = "(", Action = AutofillActionKind.Text, Text = "a" }));
        var rule = rules.Add(new AutofillRule
        {
            Name = "sudo password", Pattern = "sudo password", Action = AutofillActionKind.Text, Text = "secret",
            Scope = " prod , ops ", Priority = 5, SendWithoutConfirm = true,
        });
        Assert.AreEqual("prod,ops", rule.Scope);
        Assert.HasCount(1, rules.List());
        rules.Update(rule with { Priority = 9 }, rules.GetRevision(rule.Id)!);
        Assert.AreEqual(9, rules.Get(rule.Id)!.Priority);
        rules.Delete(rule.Id);
        Assert.IsEmpty(rules.List());
    }

    [TestMethod]
    public void Engine_matches_prompt_regex_scope_and_priority()
    {
        var rules = new[]
        {
            new AutofillRule { Name = "any", Pattern = "", Action = AutofillActionKind.Text, Text = "x", Priority = 1 },
            new AutofillRule { Name = "sudo", Pattern = "sudo", IsRegex = false, Action = AutofillActionKind.Text, Text = "y", Priority = 10, Scope = "prod/web" },
            new AutofillRule { Name = "regex", Pattern = @"\[sudo\].*password", IsRegex = true, Action = AutofillActionKind.Text, Text = "z", Priority = 5 },
            new AutofillRule { Name = "disabled", Pattern = "", Enabled = false, Action = AutofillActionKind.Text, Text = "d" },
        };
        var input = new AutofillMatchInput("deploy@web: [sudo] password for deploy:", "web-1", "prod/web/api", "deploy");
        var matches = AutofillEngine.MatchRules(rules, input);
        Assert.AreEqual("sudo", matches[0].Name);
        Assert.IsTrue(matches.Any(m => m.Name == "regex"));
        Assert.IsTrue(matches.Any(m => m.Name == "any"));
        Assert.IsFalse(matches.Any(m => m.Name == "disabled"));

        var otherHost = new AutofillMatchInput("Password:", "lab-1", "lab", "root");
        var otherMatches = AutofillEngine.MatchRules(rules, otherHost);
        Assert.IsFalse(otherMatches.Any(m => m.Name == "sudo"));
        Assert.IsTrue(otherMatches.Any(m => m.Name == "any"));
        Assert.IsTrue(LoginPromptText.IsPasswordPrompt("user@host's password: "));
        Assert.IsTrue(LoginPromptText.IsPasswordPrompt("请输入密码："));
        Assert.IsFalse(LoginPromptText.IsPasswordPrompt("$ ls"));
        Assert.AreEqual("[sudo] password:", LoginPromptText.ExtractPromptLine("x\r\n[sudo] password: "));
    }

    [TestMethod]
    public void Settings_vm_saves_identity_to_vault_and_autofill_rule()
    {
        var vm = new SettingsPageViewModel(new SettingsService(_store), _ => { }, _vault, null, null, null, _services.Identities, _services.AutofillRules);
        vm.Automation.IdentityName = "deploy";
        vm.Automation.IdentityUsername = "deploy";
        vm.Automation.IdentityPassword = "pw123";
        vm.Automation.AddIdentityCommand.Execute(null);
        Assert.HasCount(1, vm.Automation.Identities);
        StringAssert.Contains(vm.Automation.IdentityStatusMessage, "已保存");
        var identity = _services.Identities.List().Single();
        var secret = IdentitySecret.TryParse(_vault.GetSecret(identity.VaultName));
        Assert.AreEqual("pw123", secret!.Password);

        vm.Automation.AutofillName = "sudo";
        vm.Automation.AutofillPattern = "sudo";
        vm.Automation.SelectedAutofillAction = vm.Automation.AutofillActionOptions.First(o => o.Value == AutofillActionKind.Password);
        vm.Automation.SelectedAutofillIdentity = vm.Automation.AutofillIdentityOptions.First(o => o.Value == identity.Id);
        vm.Automation.AutofillScope = "prod";
        vm.Automation.AddAutofillRuleCommand.Execute(null);
        Assert.HasCount(1, vm.Automation.AutofillRules);
        StringAssert.Contains(vm.Automation.AutofillStatusMessage, "已添加");
        vm.Automation.SelectedAutofillRule = vm.Automation.AutofillRules[0];
        vm.Automation.DeleteAutofillRuleCommand.Execute(null);
        Assert.IsEmpty(vm.Automation.AutofillRules);
        vm.Automation.SelectedIdentity = vm.Automation.Identities[0];
        vm.Automation.DeleteIdentityCommand.Execute(null);
        Assert.IsEmpty(vm.Automation.Identities);
        Assert.IsFalse(_vault.HasSecret(identity.VaultName));
    }

    private sealed class FakeSession : TerminalSessionViewModel
    {
        public FakeSession(string? label = null) : base(TerminalPreferences.Default) => HostLabelOverride = label;
        public string? HostLabelOverride { get; }
        public override string Title => "fake";
        public override string Subtitle => "fake";
        public override string? HostLabelForAutofill => HostLabelOverride;
        public List<string> Inputs { get; } = [];
        public override Task StartAsync() => Task.CompletedTask;
        public override Task SendInputAsync(byte[] data)
        {
            TrackInput(data);
            Inputs.Add(Encoding.UTF8.GetString(data));
            return Task.CompletedTask;
        }
        public override void Resize(int columns, int rows) { }
        public override void Close() { StopRecording(); StopOutputLogging(); }
        public void Feed(string text) => FeedAndRedraw(Encoding.UTF8.GetBytes(text));
    }

    [TestMethod]
    public async Task Main_window_resolves_candidates_and_auto_sends_without_confirmation()
    {
        var identity = _services.Identities.Add(new Identity { Name = "deploy", Username = "deploy" });
        _vault.SetSecret(identity.VaultName, IdentitySecret.Serialize(new IdentitySecret("pw123")));
        var rule = _services.AutofillRules.Add(new AutofillRule
        {
            Name = "prod-sudo", Pattern = "password", Action = AutofillActionKind.Password,
            IdentityId = identity.Id, Scope = "web", SendWithoutConfirm = true, Priority = 10,
        });
        using var vm = new MainWindowViewModel(_services);
        var session = new FakeSession("web-1");
        vm.Workspace.AddTab(session);
        var candidates = vm.ResolveAutofillCandidates(session, "[sudo] password:");
        Assert.IsTrue(candidates.Any(c => c.Label.Contains("prod-sudo") && c.Value == "pw123"));
        session.Feed("[sudo] password: ");
        var deadline = DateTime.UtcNow.AddSeconds(2);
        while (!session.Inputs.Any(i => i.Contains("pw123")) && DateTime.UtcNow < deadline)
            await Task.Delay(20);
        Assert.IsTrue(session.Inputs.Any(i => i == "pw123\r"));
        vm.Workspace.CloseAll();
    }
}

[TestClass]
public sealed class BroadcastTargetTests
{
    private sealed class FakeSession : TerminalSessionViewModel
    {
        public FakeSession() : base(TerminalPreferences.Default) { }
        public override string Title => "fake";
        public override string Subtitle => "fake";
        public List<string> Inputs { get; } = [];
        public override Task StartAsync() => Task.CompletedTask;
        public override Task SendInputAsync(byte[] data)
        {
            Inputs.Add(Encoding.UTF8.GetString(data));
            return Task.CompletedTask;
        }
        public override void Resize(int columns, int rows) { }
        public override void Close() { StopRecording(); StopOutputLogging(); }
        public override TerminalSessionViewModel? DuplicateSession() => new FakeSession();
    }

    [TestMethod]
    public async Task Broadcast_targets_restrict_and_clear_to_all_panes()
    {
        var workspace = new TerminalWorkspaceViewModel();
        var s1 = new FakeSession();
        var s2 = new FakeSession();
        var s3 = new FakeSession();
        workspace.RestoreTab([s1, s2, s3], 0, SplitOrientation.Columns, false, null, false, true);
        workspace.IsBroadcastInput = true;
        Assert.IsFalse(workspace.HasBroadcastTargets);

        workspace.SetBroadcastTargets([s2]);
        Assert.IsTrue(workspace.HasBroadcastTargets);
        Assert.HasCount(1, workspace.BroadcastTargets);
        await workspace.SendInputAsync(s1, Encoding.UTF8.GetBytes("x"));
        Assert.IsEmpty(s1.Inputs);
        Assert.HasCount(1, s2.Inputs);
        Assert.IsEmpty(s3.Inputs);

        workspace.ClearBroadcastTargets();
        await workspace.SendInputAsync(s1, Encoding.UTF8.GetBytes("y"));
        Assert.HasCount(1, s1.Inputs);
        Assert.HasCount(2, s2.Inputs);
        Assert.HasCount(1, s3.Inputs);

        workspace.SetBroadcastTargets([s2, s3]);
        workspace.CloseAll();
        Assert.IsFalse(workspace.HasBroadcastTargets);
    }
}
