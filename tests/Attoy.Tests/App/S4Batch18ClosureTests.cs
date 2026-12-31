using System.IO.Compression;
using System.Text;
using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.Core.Settings;
using Attoy.Infrastructure.Storage;
using Attoy.Protocols.Local;
using Attoy.Terminal;

namespace Attoy.Tests.App;

[TestClass]
public sealed class S4Batch18ClosureTests
{
    [TestMethod]
    public void Automation_settings_is_a_dedicated_child_viewmodel_with_resourceized_actions()
    {
        var dir = Path.Combine(Path.GetTempPath(), "attoy-s4-b18-automation-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            using var store = ConfigStore.Open(Path.Combine(dir, "config.db"));
            var settings = new SettingsService(store);
            var vm = new SettingsPageViewModel(settings, _ => { }, store: store);
            Assert.IsInstanceOfType<AutomationSettingsViewModel>(vm.Automation);
            Assert.IsEmpty(typeof(SettingsPageViewModel).GetProperties()
                .Where(property => property.Name is "HighlightRules" or "TriggerRules" or "AutofillRules" or "Identities"));
            Assert.HasCount(8, vm.Automation.HighlightColorOptions);
            Assert.HasCount(12, vm.Automation.TriggerActionOptions);
            Assert.HasCount(3, vm.Automation.AutofillActionOptions);
            foreach (var language in new[] { "en", "zh-CN", "zh-TW" })
            {
                var label = Localization.T(language, "settings.automation.highlight_added_format", "");
                StringAssert.Contains(label, "{0}");
            }
            Assert.AreEqual("Highlight rule deleted.", Localization.T("en", "settings.automation.highlight_deleted", ""));
            Assert.AreEqual("高亮規則已刪除。", Localization.T("zh-TW", "settings.automation.highlight_deleted", ""));
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [TestMethod]
    public async Task Background_scheduler_queues_by_priority_tracks_progress_and_cancels_by_id()
    {
        using var tasks = new AppBackgroundTasks { MaxConcurrency = 1 };
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = tasks.ScheduleAsync("first", token => gate.Task.WaitAsync(token), AppBackgroundTaskPriority.High);
        SpinWait.SpinUntil(() => tasks.ActiveCount == 1, 1000);
        var active = tasks.ActiveTasks.Single();
        Assert.AreEqual("first", active.Name);
        Assert.AreEqual((int)AppBackgroundTaskPriority.High, active.Priority);
        tasks.ReportProgress(active.Id, 0.5);
        Assert.AreEqual(0.5, tasks.ActiveTasks.Single().Progress);

        var low = tasks.ScheduleAsync("low", _ => Task.CompletedTask, AppBackgroundTaskPriority.Low);
        var high = tasks.ScheduleAsync("high", _ => Task.CompletedTask, AppBackgroundTaskPriority.High);
        Assert.AreEqual(2, tasks.QueuedCount);
        var queued = tasks.QueuedTasks;
        Assert.AreEqual("high", queued[0].Name);
        Assert.AreEqual("low", queued[1].Name);

        // Cancel a queued task by id; cancellation of a queued entry must complete its caller and leave history.
        Assert.IsTrue(tasks.Cancel(queued[1].Id));
        await low;
        Assert.AreEqual(1, tasks.QueuedCount);
        Assert.IsTrue(tasks.History.Any(record => record.Name == "low" && record.Status == "canceled"));

        // Cancelling the running task by id unblocks the queue and runs the high-priority entry next.
        Assert.IsTrue(tasks.Cancel(active.Id));
        await first;
        await high;
        SpinWait.SpinUntil(() => tasks.ActiveCount == 0 && tasks.QueuedCount == 0, 1000);
        Assert.AreEqual(0, tasks.ActiveCount);
        Assert.IsTrue(tasks.History.Any(record => record.Name == "first" && record.Status == "canceled"));
        Assert.IsTrue(tasks.History.Any(record => record.Name == "high" && record.Status == "completed"));
    }

    [TestMethod]
    public void Wsl_distro_output_parser_handles_utf16_bom_no_bom_and_utf8_with_markers()
    {
        var utf16Bom = Encoding.Unicode.GetPreamble()
            .Concat(Encoding.Unicode.GetBytes("Ubuntu\r\n* Debian\r\n\r\nUbuntu\r\n"))
            .ToArray();
        CollectionAssert.AreEqual(new[] { "Ubuntu", "Debian" }, WslDistroParser.Parse(utf16Bom).ToList());
        var utf16NoBom = Encoding.Unicode.GetBytes("Alpine\n");
        CollectionAssert.AreEqual(new[] { "Alpine" }, WslDistroParser.Parse(utf16NoBom).ToList());
        var utf8 = Encoding.UTF8.GetBytes("Windows Subsystem for Linux Distributions:\r\n* kali-linux\r\nopenSUSE\r\n");
        CollectionAssert.AreEqual(new[] { "kali-linux", "openSUSE" }, WslDistroParser.Parse(utf8).ToList());
        Assert.IsEmpty(WslDistroParser.Parse([]));
        Assert.IsEmpty(WslDistroParser.ParseText("\0\r\n*\r\n"));
    }

    [TestMethod]
    public void Kitty_graphics_supports_zlib_query_transmit_only_placement_crops_and_delete_selectors()
    {
        var state = new TerminalImageState();
        var rgba = new byte[] { 10, 20, 30, 255 };
        byte[] compressed;
        using (var output = new MemoryStream())
        {
            using (var zlib = new ZLibStream(output, CompressionLevel.SmallestSize, leaveOpen: true))
                zlib.Write(rgba, 0, rgba.Length);
            compressed = output.ToArray();
        }
        Assert.IsTrue(state.FeedApc($"Gf=32,a=T,i=20,s=1,v=1,o=z,c=2,r=1,m=0;{Convert.ToBase64String(compressed)}", row: 4, column: 5));
        var image = state.Images.Single(i => i.Id == 20);
        Assert.AreEqual((byte)255, image.Rgba![3]);
        Assert.AreEqual("OK", state.TakeResponses().Single().Split(';')[1].TrimEnd('\x1b', '\\'));

        // Query responses are also surfaced through the emulator response queue.
        Assert.IsTrue(state.FeedApc("Ga=q,i=21"));
        StringAssert.Contains(state.TakeResponses().Single(), "i=21;OK");
        var term = new TerminalEmulator(80, 24);
        term.Feed(Encoding.UTF8.GetBytes("\x1b_Gi=22,a=q\x1b\\"));
        StringAssert.Contains(Encoding.ASCII.GetString(term.TakeResponses()), "i=22;OK");

        // Transmit-only stores image data; placement reuses it with cell/pixel offsets and source crop.
        Assert.IsTrue(state.FeedApc($"Gf=32,a=t,i=23,s=1,v=1,c=3,r=2,x=0,y=0,w=1,h=1;{Convert.ToBase64String(rgba)}"));
        Assert.IsFalse(state.Images.Any(i => i.Id == 23));
        Assert.IsTrue(state.FeedApc("Ga=p,i=23,p=7,X=4,Y=6,z=9", row: 10, column: 20));
        var placed = state.Images.Single(i => i.Id == 23);
        Assert.AreEqual(10, placed.Row);
        Assert.AreEqual(20, placed.Column);
        Assert.AreEqual(3, placed.CellsWide);
        Assert.AreEqual(2, placed.CellsHigh);
        Assert.AreEqual(7, placed.PlacementId);
        Assert.AreEqual(4, placed.XOffset);
        Assert.AreEqual(6, placed.YOffset);
        Assert.AreEqual(9, placed.ZIndex);
        Assert.IsTrue(state.FeedApc("Ga=p,i=23,p=8,P=1,H=3,V=2"));
        var relative = state.Images.Last();
        Assert.IsTrue(relative.RelativePlacement);
        Assert.AreEqual(12, relative.Row);
        Assert.AreEqual(23, relative.Column);

        // Delete placement, range intersection, then image data.
        Assert.IsTrue(state.FeedApc("Ga=d,d=p,p=7"));
        Assert.IsFalse(state.Images.Any(i => i.PlacementId == 7));
        Assert.IsTrue(state.FeedApc("Ga=d,d=r,x=20,y=10,w=10,h=5"));
        Assert.IsFalse(state.Images.Any(i => i.Id == 23));
        Assert.IsTrue(state.FeedApc("Ga=d,d=I,i=23"));
        Assert.IsFalse(state.FeedApc("Ga=p,i=23"));

        // A compressed payload expanding beyond the 4 MiB bound must fail closed.
        var bomb = new byte[TerminalImageState.MaxImageBytes + 1];
        using var bombOut = new MemoryStream();
        using (var zlib = new ZLibStream(bombOut, CompressionLevel.SmallestSize, leaveOpen: true))
            zlib.Write(bomb, 0, bomb.Length);
        Assert.IsFalse(state.FeedApc($"Gf=32,a=T,i=24,s=1,v=1,o=z;{Convert.ToBase64String(bombOut.ToArray())}"));
        Assert.IsFalse(state.Images.Any(i => i.Id == 24));
        StringAssert.Contains(state.LastError, "4 MiB");
    }

    [TestMethod]
    public void Larger_deterministic_terminal_and_kitty_fuzz_corpus_never_throws()
    {
        var random = new Random(20261231);
        var engine = new TerminalEmulator(90, 30, scrollbackLimit: 700);
        var state = new TerminalImageState();
        var seeds = new[]
        {
            "\x1b_Gi=1,a=q\x1b\\",
            "\x1b_Gf=32,a=T,i=2,s=2,v=2,c=2,r=1,o=z;eJzLSM3JyQcABiwCFQ==\x1b\\",
            "\x1b_Ga=p,i=2,p=1,X=2,Y=3,z=4\x1b\\",
            "\x1b_Ga=d,d=p,p=1\x1b\\",
            "\x1b]133;A\x07$ \x1b]133;C\x07seq 1 3\r\n1\r\n2\r\n3\r\n\x1b]133;D;0\x07",
            "\x1bPq#0;2;100;0;0~-~-\x1b\\",
            "\x1b]1337;File=inline=1;width=2;height=2:QUJD\x07",
            "\x1b[?1049h\x1b[?25l\x1b[2J\x1b[Hwide界e\u0301\x1b[?1049l",
        };
        foreach (var seed in seeds)
        {
            engine.Feed(Encoding.UTF8.GetBytes(seed));
            if (seed.StartsWith("\x1b_G", StringComparison.Ordinal)) state.FeedApc(seed[3..^2]);
        }
        string[] actions = ["T", "t", "q", "p", "d", "D", "x"];
        for (var i = 0; i < 1200; i++)
        {
            var length = random.Next(1, 240);
            var bytes = new byte[length];
            random.NextBytes(bytes);
            switch (i % 6)
            {
                case 0: bytes[0] = 0x1b; break;
                case 1: if (length > 2) { bytes[0] = 0x1b; bytes[1] = (byte)']'; } break;
                case 2: if (length > 2) { bytes[0] = 0x1b; bytes[1] = (byte)'_'; } break;
                case 3: if (length > 3) { bytes[0] = 0x1b; bytes[1] = (byte)'P'; bytes[2] = (byte)'q'; } break;
            }
            engine.Feed(bytes);
            if (i % 5 == 0) engine.Resize(random.Next(10, 140), random.Next(4, 50));
            if (i % 3 == 0)
            {
                var id = random.Next(1, 9);
                var action = actions[random.Next(actions.Length)];
                var payload = Convert.ToBase64String(bytes);
                var body = $"Gi={id},a={action},f={(i % 2 == 0 ? 32 : 24)},s=1,v=1,m=0" + (action is "T" or "t" ? ";" + payload : "");
                state.FeedApc(body, random.Next(0, 40), random.Next(0, 80));
            }
            if (i % 17 == 0) state.FeedSixel(Encoding.ASCII.GetString(bytes));
            if (i % 29 == 0) _ = state.TakeResponses();
        }
        Assert.IsLessThanOrEqualTo(700, engine.ScrollbackCount);
        Assert.IsLessThanOrEqualTo(TerminalImageState.MaxImages, state.Images.Count);
        Assert.IsGreaterThan(0, engine.TotalLines);
    }
}
