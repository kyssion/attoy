using System.Text;
using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.Core.Settings;
using Attoy.Core.Hosts;
using Attoy.Core.Records;
using Attoy.Infrastructure.Storage;
using Attoy.Terminal;

namespace Attoy.Tests.App;

[TestClass]
public sealed class S4Batch16ClosureTests
{
    [TestMethod]
    public void Kitty_chunked_multi_id_placement_delete_and_limits_work()
    {
        var state = new TerminalImageState();
        // Two interleaved chunked images with placement columns/rows.
        Assert.IsTrue(state.FeedApc("Gf=32,a=T,i=7,s=1,v=1,c=3,r=2,m=1;AAEC", row: 2, column: 4));
        Assert.IsTrue(state.FeedApc("Gf=32,a=T,i=8,s=1,v=1,m=1;AwQF", row: 3, column: 0));
        Assert.IsTrue(state.FeedApc("Gm=0,i=7;/w==", row: 2, column: 4));
        Assert.IsTrue(state.FeedApc("Gm=0,i=8;Bg==", row: 3, column: 0));
        Assert.HasCount(2, state.Images);
        var first = state.Images.Single(i => i.Id == 7);
        Assert.AreEqual(3, first.CellsWide);
        Assert.AreEqual(2, first.CellsHigh);
        Assert.AreEqual(2, first.Row);
        Assert.AreEqual(4, first.Column);
        Assert.AreEqual((byte)255, first.Rgba![3]);
        var second = state.Images.Single(i => i.Id == 8);
        Assert.AreEqual(3, second.Row);

        // Lowercase d deletes by id; uppercase D clears all Kitty images.
        Assert.IsTrue(state.FeedApc("Ga=d,i=7"));
        Assert.HasCount(1, state.Images);
        Assert.AreEqual(8, state.Images[0].Id);
        Assert.IsTrue(state.FeedApc("Ga=D"));
        Assert.IsEmpty(state.Images);

        // RGB channel mismatch, invalid base64, oversized declared pixels and unsupported format.
        Assert.IsFalse(state.FeedApc("Gf=24,a=T,i=9,s=2,v=2;AAEC"));
        Assert.IsFalse(state.FeedApc("Gf=100,a=T,i=10;%%%"));
        Assert.IsFalse(state.FeedApc("Gf=100,a=T,i=11,s=3000,v=3000;QUJD"));
        Assert.IsFalse(state.FeedApc("Gf=99,a=T,i=12;QUJD"));
        Assert.IsTrue(state.FeedApc("Gf=100,a=T,i=13;QUJD"));
        Assert.AreEqual("kitty", state.Images[^1].Protocol);
    }

    [TestMethod]
    public void Terminal_and_kitty_deterministic_fuzz_inputs_never_throw()
    {
        var random = new Random(20261230);
        var engine = new TerminalEmulator(80, 24, scrollbackLimit: 500);
        var state = new TerminalImageState();
        var seeds = new[]
        {
            "\x1b]133;A\x07$ \x1b]133;C\x07cmd\r\nout\r\n\x1b]133;D;0\x07",
            "\x1b_Ga=T,f=32,s=2,v=2,i=1;AAAAAAAAAAAAAAAAAAAAAA==\x1b\\",
            "\x1b]1337;File=inline=1;width=2;height=2:QUJD\x07",
            "\x1bPq#0;2;100;0;0~\x1b\\",
            "\x1b[?1049h\x1b[2J\x1b[1;1Hwide界e\u0301\x1b[?1049l",
            "\x1b[?9001h\x1b[?2004h\x1b[?1000h\x1b[?1006h\x1b]0;title\x07",
        };
        foreach (var seed in seeds)
        {
            engine.Feed(Encoding.UTF8.GetBytes(seed));
            state.FeedApc(seed.StartsWith("\x1b_G", StringComparison.Ordinal) ? seed[3..^2] : seed);
        }
        for (var i = 0; i < 160; i++)
        {
            var length = random.Next(1, 160);
            var bytes = new byte[length];
            random.NextBytes(bytes);
            // Bias some inputs toward escape-sequence prefixes to exercise parser branches.
            if (i % 4 == 0) bytes[0] = 0x1b;
            if (i % 4 == 1 && length > 2) { bytes[0] = 0x1b; bytes[1] = (byte)']'; }
            if (i % 4 == 2 && length > 2) { bytes[0] = 0x1b; bytes[1] = (byte)'_'; }
            engine.Feed(bytes);
            if (i % 7 == 0) engine.Resize(random.Next(10, 120), random.Next(4, 40));
            if (i % 5 == 0) state.FeedApc("G" + Convert.ToBase64String(bytes));
            if (i % 11 == 0) state.FeedSixel(Encoding.ASCII.GetString(bytes));
        }
        Assert.IsGreaterThan(0, engine.TotalLines);
        Assert.IsLessThanOrEqualTo(TerminalImageState.MaxImages, state.Images.Count);
        Assert.IsLessThanOrEqualTo(500, engine.ScrollbackCount);
    }

    [TestMethod]
    public void Settings_category_child_viewmodels_and_option_catalog_are_wired()
    {
        var dir = Path.Combine(Path.GetTempPath(), "attoy-s4-b16-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            using var store = ConfigStore.Open(Path.Combine(dir, "config.db"));
            var settings = new SettingsService(store);
            var vm = new SettingsPageViewModel(settings, _ => { }, store: store);
            Assert.IsInstanceOfType<McpSettingsViewModel>(vm.Mcp);
            Assert.IsInstanceOfType<BackupSyncSettingsViewModel>(vm.BackupSync);
            Assert.IsNotEmpty(vm.Mcp.McpAccessOptions);
            Assert.HasCount(14, vm.BackupSync.SyncScopes);
            var defaults = SettingsOptionCatalog.Create();
            Assert.HasCount(13, defaults.Categories);
            Assert.HasCount(3, defaults.LanguageOptions);
            Assert.IsTrue(defaults.Shortcuts.Any(s => s.Keys.Contains("Shift + P", StringComparison.Ordinal)));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    [TestMethod]
    public async Task Background_task_events_publish_running_then_completed_and_cancel_all()
    {
        var dir = Path.Combine(Path.GetTempPath(), "attoy-s4-b16-tasks-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            using var store = ConfigStore.Open(Path.Combine(dir, "config.db"));
            var settings = new Attoy.Core.Settings.SettingsService(store);
            using var services = AppServiceFactory.Create(store, settings, new HostCatalog(store), dir);
            var events = new List<AppTaskChangedEvent>();
            using var sub = services.Events.Subscribe<AppTaskChangedEvent>(events.Add);
            var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var task = services.BackgroundTasks.RunAsync("named-task", token => gate.Task.WaitAsync(token));
            SpinWait.SpinUntil(() => services.BackgroundTasks.ActiveCount == 1, 1000);
            Assert.IsTrue(events.Any(e => e.Name == "named-task" && e.Status == "running" && e.ActiveCount == 1),
                string.Join(" | ", events.Select(e => $"{e.Name}:{e.Status}:{e.ActiveCount}")));
            gate.SetResult(true);
            await task;
            SpinWait.SpinUntil(() => services.BackgroundTasks.ActiveCount == 0, 1000);
            Assert.IsTrue(events.Any(e => e.Name == "named-task" && e.Status == "completed" && e.ActiveCount == 0));

            var never = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var hanging = services.BackgroundTasks.RunAsync("cancel-task", token => never.Task.WaitAsync(token));
            SpinWait.SpinUntil(() => services.BackgroundTasks.ActiveCount == 1, 1000);
            services.BackgroundTasks.CancelAll();
            await hanging;
            SpinWait.SpinUntil(() => services.BackgroundTasks.ActiveCount == 0, 1000);
            Assert.IsTrue(events.Any(e => e.Name == "cancel-task" && e.Status == "canceled"));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}
