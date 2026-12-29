using System.Collections.ObjectModel;
using Attoy.App.Services;
using Attoy.App.ViewModels;

namespace Attoy.Tests.App;

[TestClass]
public sealed class S410ArchitectureRuntimeTests
{
    [TestMethod]
    public void Navigation_controller_orders_filters_hides_and_preserves_required_pages()
    {
        var items = new ObservableCollection<NavItem>
        {
            new() { Id = "hosts", Title = "主机", Glyph = "h" },
            new() { Id = "terminal", Title = "终端", Glyph = "t" },
            new() { Id = "monitor", Title = "监控台", Glyph = "m" },
            new() { Id = "notes", Title = "笔记", Glyph = "n", IsFeatureHidden = true },
            new() { Id = "settings", Title = "设置", Glyph = "s" },
        };
        var controller = new NavigationController(items,
            () => true,
            () => ["hosts", "monitor"],
            () => ["settings", "terminal"]);
        controller.ApplyPreferences();
        CollectionAssert.AreEqual(new[] { "settings", "terminal", "hosts", "monitor", "notes" },
            items.Select(item => item.Id).ToList());
        Assert.IsTrue(items.Single(i => i.Id == "settings").IsVisibleInNav);
        Assert.IsTrue(items.Single(i => i.Id == "terminal").IsVisibleInNav);
        Assert.IsFalse(items.Single(i => i.Id == "hosts").IsVisibleInNav);
        Assert.IsFalse(items.Single(i => i.Id == "monitor").IsVisibleInNav);
        Assert.IsFalse(items.Single(i => i.Id == "notes").IsVisibleInNav);
        Assert.IsEmpty(controller.Filter("host"));
        controller.MarkSelected("terminal");
        Assert.AreEqual("terminal", items.Single(i => i.IsSelected).Id);
        Assert.HasCount(1, controller.Filter("终").ToList());
        controller.ResetSelection();
        Assert.IsFalse(items.Any(i => i.IsSelected));
    }

    [TestMethod]
    public async Task Background_task_registry_tracks_completion_failure_cancellation_and_disposal()
    {
        using var registry = new AppBackgroundTasks();
        var changed = 0;
        registry.Changed += () => changed++;
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var task = registry.RunAsync("wait", async token =>
        {
            await gate.Task.WaitAsync(token);
        });
        SpinWait.SpinUntil(() => registry.ActiveCount == 1, 1000);
        Assert.AreEqual(1, registry.ActiveCount);
        gate.SetResult(true);
        await task;
        SpinWait.SpinUntil(() => registry.ActiveCount == 0, 1000);
        Assert.AreEqual(0, registry.ActiveCount);
        Assert.AreEqual(1, registry.CompletedCount);
        Assert.IsGreaterThanOrEqualTo(2, changed);

        await registry.RunAsync("fail", _ => throw new InvalidOperationException("boom"));
        Assert.AreEqual(1, registry.FailedCount);
        StringAssert.Contains(registry.LastError, "boom");

        var never = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var hanging = registry.RunAsync("hang", async token => await never.Task.WaitAsync(token));
        SpinWait.SpinUntil(() => registry.ActiveCount == 1, 1000);
        registry.CancelAll();
        await hanging;
        SpinWait.SpinUntil(() => registry.ActiveCount == 0, 1000);
        Assert.AreEqual(0, registry.ActiveCount);
        Assert.AreEqual(1, registry.CompletedCount);
    }

    [TestMethod]
    public void Event_bus_dispatches_typed_events_and_unsubscribes()
    {
        var bus = new AppEventBus();
        var opened = new List<AppSessionEvent>();
        var data = 0;
        var sub = bus.Subscribe<AppSessionEvent>(opened.Add);
        using var sub2 = bus.Subscribe<AppDataChangedEvent>(_ => data++);
        bus.Subscribe<AppSessionEvent>(_ => throw new InvalidOperationException("handler-failure"));
        bus.Publish(new AppSessionEvent("s1", "opened", "Terminal"));
        bus.Publish(new AppDataChangedEvent("store"));
        Assert.HasCount(1, opened);
        Assert.AreEqual("s1", opened[0].SessionKey);
        Assert.AreEqual(1, data);
        sub.Dispose();
        bus.Publish(new AppSessionEvent("s2", "closed", "Terminal"));
        Assert.HasCount(1, opened);
        sub.Dispose();
    }

    [TestMethod]
    public void App_services_expose_event_bus_and_background_tasks()
    {
        var dir = Path.Combine(Path.GetTempPath(), "attoy-s410-runtime-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            using var store = Attoy.Infrastructure.Storage.ConfigStore.Open(Path.Combine(dir, "config.db"));
            using var services = new AppServices(store, new Attoy.Core.Settings.SettingsService(store),
                new Attoy.Core.Hosts.HostCatalog(store), dir);
            Assert.IsNotNull(services.Events);
            Assert.IsNotNull(services.BackgroundTasks);
            var received = 0;
            using var sub = services.Events.Subscribe<AppDataChangedEvent>(_ => received++);
            services.Events.Publish(new AppDataChangedEvent("test"));
            Assert.AreEqual(1, received);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}
