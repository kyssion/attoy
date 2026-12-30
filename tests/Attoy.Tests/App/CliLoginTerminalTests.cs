using System.Text;
using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.Core.History;
using Attoy.Core.Hosts;
using Attoy.Core.Settings;
using Attoy.Infrastructure.Logging;
using Attoy.Infrastructure.Storage;

namespace Attoy.Tests.App;

[TestClass]
public sealed class CliLoginTerminalTests
{
    private sealed class SensitiveTestSession : TerminalSessionViewModel
    {
        public override bool IsSensitive => true;
        public override string Title => "cli-login";
        public override string Subtitle => "sensitive";
        public override Task StartAsync() => Task.CompletedTask;
        public override Task SendInputAsync(byte[] data) => Task.CompletedTask;
        public override void Resize(int columns, int rows) { }
        public override void Close() { }
        public void Submit(string command) => TrackInput(Encoding.UTF8.GetBytes(command + "\r"));
    }

    private static string CreateTempDirectory(string prefix)
    {
        var dir = Path.Combine(Path.GetTempPath(), prefix + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string CreateExecutable(string path)
    {
        File.WriteAllText(path, "#!/bin/sh\nexit 0\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    [TestMethod]
    public void Sensitive_terminal_is_excluded_from_logs_history_recording_and_duplicate()
    {
        var temp = CreateTempDirectory("attoy-cli-login-isolation");
        using var store = ConfigStore.Open(Path.Combine(temp, "config.db"));
        using var logs = new SessionLogStore(Path.Combine(temp, "session-log.db"));
        var settings = new SettingsService(store);
        var history = new CommandHistoryStore(Path.Combine(temp, "command-history.json"));
        try
        {
            var coordinator = new SessionLogCoordinator(logs, settings, history);
            var sensitive = new SensitiveTestSession();
            coordinator.Attach(sensitive);
            Assert.AreEqual(0, coordinator.ActiveCount);
            Assert.IsNull(coordinator.LogIdFor(sensitive));
            sensitive.Submit("secret-login-command");
            Assert.IsEmpty(history.Search("secret"));
            Assert.IsEmpty(logs.Query());

            var logPath = Path.Combine(temp, "sensitive.log");
            var castPath = Path.Combine(temp, "sensitive.cast");
            sensitive.StartOutputLogging(logPath);
            sensitive.StartRecording(castPath);
            Assert.IsFalse(sensitive.IsOutputLogging);
            Assert.IsFalse(sensitive.IsRecording);
            Assert.IsFalse(File.Exists(logPath));
            Assert.IsFalse(File.Exists(castPath));

            var local = new LocalTerminalViewModel(null, new AppLaunchOptions
            {
                Sensitive = true,
                LoginProgram = Path.Combine(temp, "fake-cli"),
                LoginArgs = ["login"],
            });
            Assert.IsTrue(local.IsSensitive);
            Assert.AreEqual("CLI 登录终端", local.Title);
            StringAssert.Contains(local.Subtitle, "敏感登录终端");
            Assert.IsNull(local.DuplicateSession());
            var localLog = Path.Combine(temp, "local.log");
            var localCast = Path.Combine(temp, "local.cast");
            local.StartOutputLogging(localLog);
            local.StartRecording(localCast);
            Assert.IsFalse(local.IsOutputLogging);
            Assert.IsFalse(local.IsRecording);
            Assert.IsFalse(File.Exists(localLog));
            Assert.IsFalse(File.Exists(localCast));
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch (IOException) { }
        }
    }

    [TestMethod]
    public void Workspace_state_and_ai_context_skip_sensitive_tabs_and_login_command_requests_terminal()
    {
        var temp = CreateTempDirectory("attoy-cli-login-workspace");
        using var store = ConfigStore.Open(Path.Combine(temp, "config.db"));
        var settings = new SettingsService(store);
        var services = new AppServices(store, settings, new HostCatalog(store), temp);
        var vm = new MainWindowViewModel(services, ownsSessionState: false);
        try
        {
            var normal = new LocalTerminalViewModel(null, new AppLaunchOptions());
            normal.Engine.Feed(Encoding.UTF8.GetBytes("visible terminal context"));
            vm.Workspace.AddTab(normal);
            Assert.IsNotNull(vm.GetCurrentAiTerminalContext());
            StringAssert.Contains(vm.GetCurrentAiTerminalContext(), "visible terminal context");

            var sensitive = new LocalTerminalViewModel(null, new AppLaunchOptions
            {
                Sensitive = true,
                LoginProgram = Path.Combine(temp, "sensitive-login"),
            });
            sensitive.Engine.Feed(Encoding.UTF8.GetBytes("secret login token"));
            vm.Workspace.AddTab(sensitive);
            Assert.IsNull(vm.GetCurrentAiTerminalContext());
            var mentionTargets = vm.GetAiMentionTargets();
            Assert.HasCount(1, mentionTargets);
            Assert.AreEqual("本地终端", mentionTargets[0].Title);
            Assert.IsNull(vm.GetAiMentionContext(sensitive.SessionKey));
            StringAssert.Contains(vm.GetAiMentionContext(normal.SessionKey), "visible terminal context");
            var state = vm.Workspace.CaptureSessionState();
            Assert.HasCount(1, state.Tabs);
            Assert.AreEqual("local", state.Tabs[0].Panes[0].Kind);
            Assert.AreEqual(-1, state.SelectedIndex);
            vm.Workspace.SelectedTab = vm.Workspace.Tabs[0];
            Assert.AreEqual(0, vm.Workspace.CaptureSessionState().SelectedIndex);

            var fakeCli = CreateExecutable(Path.Combine(temp, "codex"));
            var settingsVm = new SettingsPageViewModel(settings, _ => { }, aiProviders: services.AiProviders);
            settingsVm.Ai.SelectedAiCliAdapter = settingsVm.Ai.AiCliAdapterOptions.Single(option => option.Id == "codex");
            settingsVm.Ai.AiCliPath = fakeCli;
            string? requestedId = null;
            string? requestedPath = null;
            settingsVm.OpenCliLoginRequested += (id, path) =>
            {
                requestedId = id;
                requestedPath = path;
            };
            settingsVm.Ai.OpenAiCliLoginTerminalCommand.Execute(null);
            Assert.AreEqual("codex", requestedId);
            Assert.AreEqual(fakeCli, requestedPath);
            StringAssert.Contains(settingsVm.Ai.AiCliStatusMessage, "登录终端");
        }
        finally
        {
            vm.Dispose();
            services.Dispose();
            try { Directory.Delete(temp, true); } catch (IOException) { }
        }
    }
}
