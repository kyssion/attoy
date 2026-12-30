using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.Core.Hosts;
using Attoy.Core.Settings;
using Attoy.Infrastructure.Storage;

namespace Attoy.Tests.App;

[TestClass]
public sealed class S4Batch17ClosureTests
{
    [TestMethod]
    public void Settings_category_child_viewmodels_cover_remaining_categories()
    {
        var dir = Path.Combine(Path.GetTempPath(), "attoy-s4-b17-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            using var store = ConfigStore.Open(Path.Combine(dir, "config.db"));
            var settings = new SettingsService(store);
            var vm = new SettingsPageViewModel(settings, _ => { }, store: store);
            Assert.IsInstanceOfType<McpSettingsViewModel>(vm.Mcp);
            Assert.IsInstanceOfType<BackupSyncSettingsViewModel>(vm.BackupSync);
            Assert.IsInstanceOfType<CommandCatalogSettingsViewModel>(vm.CommandCatalog);
            Assert.IsInstanceOfType<ManageSettingsViewModel>(vm.Manage);
            Assert.IsInstanceOfType<AboutSettingsViewModel>(vm.About);
            Assert.IsInstanceOfType<GeneralSettingsViewModel>(vm.General);
            Assert.IsInstanceOfType<ThemeSettingsViewModel>(vm.Theme);
            Assert.IsInstanceOfType<AiSettingsViewModel>(vm.Ai);
            Assert.IsGreaterThanOrEqualTo(12, vm.Theme.TerminalSchemeOptions.Count);
            Assert.IsNotEmpty(vm.Ai.AiProviderKindOptions);
            Assert.IsNotEmpty(vm.Manage.ManagementShortcuts);
            Assert.IsNotEmpty(vm.General.TerminalWordDelimiters);
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [TestMethod]
    public async Task Background_task_center_tracks_active_completion_cancel_and_open_monitor()
    {
        using var tasks = new AppBackgroundTasks();
        var opened = 0;
        using var center = new BackgroundTaskCenterViewModel(tasks, () => opened++, action => action());
        Assert.IsFalse(center.HasActive);
        Assert.IsNotEmpty(center.Summary);
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var running = tasks.RunAsync("center-task", token => gate.Task.WaitAsync(token));
        SpinWait.SpinUntil(() => center.HasActive, 1000);
        Assert.IsTrue(center.HasActive);
        Assert.AreEqual(1, center.ActiveCount);
        StringAssert.Contains(center.Summary, "1");
        center.OpenCommand.Execute(null);
        Assert.AreEqual(1, opened);
        gate.SetResult(true);
        await running;
        SpinWait.SpinUntil(() => !center.HasActive, 1000);
        Assert.AreEqual(0, center.ActiveCount);
        Assert.IsTrue(center.HasRecent);
        Assert.IsTrue(center.RecentTasks.Any(t => t.Name == "center-task"));

        var never = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var hanging = tasks.RunAsync("cancel-center", token => never.Task.WaitAsync(token));
        SpinWait.SpinUntil(() => center.HasActive, 1000);
        center.CancelAllCommand.Execute(null);
        await hanging;
        SpinWait.SpinUntil(() => !center.HasActive, 1000);
        Assert.IsFalse(center.HasActive);
    }

    [TestMethod]
    public async Task Service_factory_builds_complete_service_graph_and_publishes_task_events()
    {
        var dir = Path.Combine(Path.GetTempPath(), "attoy-s4-b17-services-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            using var store = ConfigStore.Open(Path.Combine(dir, "config.db"));
            var settings = new SettingsService(store);
            using var services = AppServiceFactory.Create(store, settings, new HostCatalog(store), dir);
            Assert.IsNotNull(services.Notes);
            Assert.IsNotNull(services.Events);
            Assert.IsNotNull(services.BackgroundTasks);
            Assert.IsNotNull(services.AiClient);
            var events = new List<AppTaskChangedEvent>();
            using var sub = services.Events.Subscribe<AppTaskChangedEvent>(events.Add);
            await services.BackgroundTasks.RunAsync("factory-task", _ => Task.CompletedTask);
            SpinWait.SpinUntil(() => events.Any(e => e.Name == "factory-task" && e.Status == "completed"), 1000);
            Assert.IsTrue(events.Any(e => e.Status == "completed"));
            Assert.IsTrue(events.Any(e => e.Status == "running"));
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }
}
