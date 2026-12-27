using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.Core.Hosts;
using Attoy.Infrastructure.Storage;
using Attoy.Protocols.Ssh;

namespace Attoy.Tests.App;

[TestClass]
public sealed class S34LoginStepsTests
{
    private string _dir = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-login-steps-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public void Host_login_steps_validate_normalize_and_roundtrip_through_catalog()
    {
        var normalized = HostValidator.Normalize(new Host
        {
            Label = "prod",
            Address = "example.test",
            User = "deploy",
            LoginSteps = [new HostLoginStep("  Password:  ", "  {password}  "), new HostLoginStep("continue?", "yes")],
        });
        Assert.HasCount(2, normalized.LoginSteps);
        Assert.AreEqual("Password:", normalized.LoginSteps[0].Expect);
        Assert.AreEqual("{password}", normalized.LoginSteps[0].Send);
        Assert.IsEmpty(HostValidator.Validate(normalized));

        var invalid = HostValidator.Validate(normalized with { LoginSteps = [new HostLoginStep(" ", "x")] });
        Assert.IsTrue(invalid.Any(error => error.Contains("期望文本不能为空")));
        invalid = HostValidator.Validate(normalized with { LoginSteps = [new HostLoginStep("Password:", "bad\u0001")] });
        Assert.IsTrue(invalid.Any(error => error.Contains("控制字符")));
        invalid = HostValidator.Validate(normalized with { LoginSteps = [new HostLoginStep("Password:", new string('x', 1025))] });
        Assert.IsTrue(invalid.Any(error => error.Contains("不能超过 1024")));
        invalid = HostValidator.Validate(normalized with
        {
            LoginSteps = Enumerable.Range(0, HostValidator.MaxLoginSteps + 1)
                .Select(index => new HostLoginStep($"prompt{index}", "ok")).ToList(),
        });
        Assert.IsTrue(invalid.Any(error => error.Contains("最多允许 32")));
        invalid = HostValidator.Validate(normalized with { LoginSteps = null! });
        Assert.IsTrue(invalid.Any(error => error.Contains("不能为空值")));

        var dbPath = Path.Combine(_dir, "config.db");
        using (var store = ConfigStore.Open(dbPath))
        {
            var catalog = new HostCatalog(store);
            var added = catalog.Add(normalized with { LoginSteps = [new HostLoginStep("Password:", "{password}"), new HostLoginStep("continue?", "yes")] });
            Assert.HasCount(2, added.LoginSteps);
        }
        using (var reopened = ConfigStore.Open(dbPath))
        {
            var host = new HostCatalog(reopened).List().Single();
            Assert.HasCount(2, host.LoginSteps);
            Assert.AreEqual("Password:", host.LoginSteps[0].Expect);
            Assert.AreEqual("{password}", host.LoginSteps[0].Send);
            Assert.AreEqual("continue?", host.LoginSteps[1].Expect);
            Assert.AreEqual("yes", host.LoginSteps[1].Send);
        }
    }

    [TestMethod]
    public void Login_steps_parser_formats_and_host_page_save_validation()
    {
        var steps = HostsPageViewModel.ParseLoginSteps("Password: => {password}\n# comment\n\ncontinue? => yes");
        Assert.HasCount(2, steps);
        Assert.AreEqual("Password:", steps[0].Expect);
        Assert.AreEqual("{password}", steps[0].Send);
        Assert.AreEqual("continue?", steps[1].Expect);
        Assert.AreEqual("yes", steps[1].Send);
        Assert.AreEqual($"Password: => {{password}}{Environment.NewLine}continue? => yes", HostsPageViewModel.FormatLoginSteps(steps));
        Assert.IsEmpty(HostsPageViewModel.ParseLoginSteps("  \n# only comment"));
        var formatError = Assert.ThrowsExactly<FormatException>(() => HostsPageViewModel.ParseLoginSteps("Password: no arrow"));
        StringAssert.Contains(formatError.Message, "expect => send");
        var missingExpect = Assert.ThrowsExactly<FormatException>(() => HostsPageViewModel.ParseLoginSteps("=> yes"));
        StringAssert.Contains(missingExpect.Message, "缺少期望文本");
        var missingSend = Assert.ThrowsExactly<FormatException>(() => HostsPageViewModel.ParseLoginSteps("Password: =>"));
        StringAssert.Contains(missingSend.Message, "缺少发送内容");

        using var store = ConfigStore.Open(Path.Combine(_dir, "hosts.db"));
        var catalog = new HostCatalog(store);
        var vm = new HostsPageViewModel(catalog);
        vm.BeginNewCommand.Execute(null);
        vm.Label = "step-host";
        vm.Address = "step.example";
        vm.User = "alice";
        vm.LoginStepsText = "Password: => {password}\ncontinue? => yes";
        vm.SaveCommand.Execute(null);
        Assert.IsFalse(vm.HasError, vm.ErrorMessage);
        var saved = catalog.List().Single();
        Assert.HasCount(2, saved.LoginSteps);
        Assert.AreEqual("{password}", saved.LoginSteps[0].Send);
        vm.SelectedHost = vm.Hosts.Single();
        Assert.AreEqual("Password: => {password}" + Environment.NewLine + "continue? => yes", vm.LoginStepsText);

        vm.BeginNewCommand.Execute(null);
        vm.Label = "bad-host";
        vm.Address = "bad.example";
        vm.User = "alice";
        vm.LoginStepsText = "broken line";
        vm.SaveCommand.Execute(null);
        Assert.IsTrue(vm.HasError);
        StringAssert.Contains(vm.ErrorMessage, "登录步骤");
        Assert.HasCount(1, catalog.List());
    }

    [TestMethod]
    public void Login_step_runner_matches_split_output_handles_ansi_case_placeholder_and_missing_password()
    {
        var runner = new LoginStepRunner(
        [
            new HostLoginStep("Password:", "{password}"),
            new HostLoginStep("continue?", "yes"),
        ], "vault-pass");
        Assert.IsTrue(runner.HasPendingSteps);
        Assert.AreEqual(2, runner.TotalSteps);
        Assert.IsNull(runner.Feed("Wel"));
        Assert.IsNull(runner.Feed("come\r\nPass"));
        var first = runner.Feed("WORD: ");
        Assert.IsNotNull(first);
        Assert.AreEqual(1, first.StepNumber);
        Assert.IsTrue(first.HasSend);
        Assert.AreEqual("vault-pass", first.Send);
        StringAssert.Contains(first.Message, "1/2");
        Assert.AreEqual(1, runner.CompletedSteps);
        Assert.IsTrue(runner.HasPendingSteps);
        var second = runner.Feed("Continue?");
        Assert.IsNotNull(second);
        Assert.AreEqual(2, second.StepNumber);
        Assert.AreEqual("yes", second.Send);
        Assert.IsFalse(runner.HasPendingSteps);
        Assert.IsNull(runner.Feed("Password:"));

        var ansi = new LoginStepRunner([new HostLoginStep("Password:", "literal")]);
        var ansiAction = ansi.Feed("\x1b[31mpassword:\x1b[0m");
        Assert.IsNotNull(ansiAction);
        Assert.AreEqual("literal", ansiAction.Send);

        var missing = new LoginStepRunner(
        [
            new HostLoginStep("Password:", "{password}"),
            new HostLoginStep("continue?", "yes"),
        ]);
        var skipped = missing.Feed("Password:");
        Assert.IsNotNull(skipped);
        Assert.IsFalse(skipped.HasSend);
        Assert.IsNull(skipped.Send);
        StringAssert.Contains(skipped.Message, "登录后凭据");
        Assert.AreEqual(1, skipped.StepNumber);
        var next = missing.Feed("continue?");
        Assert.IsNotNull(next);
        Assert.AreEqual("yes", next.Send);

        var bounded = new LoginStepRunner([new HostLoginStep("tail", "done")]);
        Assert.IsNull(bounded.Feed(new string('x', LoginStepRunner.MaxBufferLength + 500)));
        var boundedAction = bounded.Feed("tail");
        Assert.IsNotNull(boundedAction);
        Assert.AreEqual("done", boundedAction.Send);
    }

    [TestMethod]
    public void Ssh_terminal_diagnostic_does_not_expose_login_step_sends()
    {
        var host = new Host
        {
            Id = "host_steps",
            Label = "steps",
            Address = "example.test",
            User = "alice",
            LoginSteps =
            [
                new HostLoginStep("Password:", "{password}"),
                new HostLoginStep("token:", "super-secret-token"),
            ],
        };
        var vm = new SshTerminalViewModel(host, new SshConnectOptions
        {
            Host = host.Address,
            Port = host.Port,
            User = host.User,
        }, loginPassword: "vault-password");
        try
        {
            var diagnostic = vm.BuildDiagnosticText();
            StringAssert.Contains(diagnostic, "LoginSteps: 2");
            Assert.DoesNotContain("super-secret-token", diagnostic);
            Assert.DoesNotContain("vault-password", diagnostic);
        }
        finally
        {
            vm.Close();
        }
    }
}
