using System.Diagnostics;
using System.Text;
using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.App.Views;
using Attoy.Core.Hosts;
using Attoy.Core.Settings;
using Attoy.Infrastructure.Storage;
using Avalonia.Headless;

namespace Attoy.Tests.App;

[TestClass]
[DoNotParallelize]
public sealed class S4HeadlessAndPerformanceBaselines
{
    [TestMethod]
    public void Headless_captures_three_key_pages_hosts_settings_and_terminal()
    {
        var dir = Path.Combine(Path.GetTempPath(), "attoy-s4-ui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        using var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessTestAppBuilder));
        session.Dispatch(() =>
        {
            using var store = ConfigStore.Open(Path.Combine(dir, "config.db"));
            var services = new AppServices(store, new SettingsService(store), new HostCatalog(store), dir);
            using var vm = new MainWindowViewModel(services, ownsSessionState: false);
            vm.Workspace.AddLocalTab();
            var window = new MainWindow { DataContext = vm };
            window.Show();
            try
            {
                var frames = new List<(string Name, int Width, int Height)>();
                void Capture(string name)
                {
                    var frame = window.CaptureRenderedFrame();
                    Assert.IsNotNull(frame);
                    frames.Add((name, frame.PixelSize.Width, frame.PixelSize.Height));
                }
                vm.SelectCommand.Execute("hosts");
                Capture("hosts");
                vm.SelectCommand.Execute("settings");
                var settingsVm = (SettingsPageViewModel)vm.CurrentPage;
                settingsVm.SearchQuery = "主题";
                Capture("settings");
                vm.SelectCommand.Execute("terminal");
                Capture("terminal");
                Assert.HasCount(3, frames);
                Assert.IsTrue(frames.All(frame => frame.Width > 0 && frame.Height > 0));
                var baselineDir = Path.Combine(FindRepositoryRoot(), "tests", "Attoy.Tests", "VisualBaselines");
                Directory.CreateDirectory(baselineDir);
                foreach (var (name, width, height) in frames)
                {
                    var path = Path.Combine(baselineDir, name + ".txt");
                    if (Environment.GetEnvironmentVariable("ATTOY_WRITE_BASELINES") == "1")
                        File.WriteAllText(path, $"{name}: {width}x{height}\n");
                    Assert.IsTrue(File.Exists(path), "missing visual baseline " + path);
                    StringAssert.Contains(File.ReadAllText(path), $"{width}x{height}");
                }
            }
            finally { window.Close(); }
        }, CancellationToken.None);
        try { Directory.Delete(dir, true); } catch (IOException) { }

    }

    private static string FindRepositoryRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (Directory.Exists(Path.Combine(current.FullName, ".git"))) return current.FullName;
            current = current.Parent;
        }
        return Environment.CurrentDirectory;
    }

    [TestMethod]
    public void Performance_baseline_startup_edit_small_transfer_and_stream_throughput()
    {
        var dir = Path.Combine(Path.GetTempPath(), "attoy-s4-perf-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            using var store = ConfigStore.Open(Path.Combine(dir, "config.db"));
            var services = new AppServices(store, new SettingsService(store), new HostCatalog(store), dir);
            var sw = Stopwatch.StartNew();
            using var vm = new MainWindowViewModel(services, ownsSessionState: false);
            sw.Stop();
            Console.WriteLine($"s4_startup_construct: {sw.ElapsedMilliseconds} ms");
            Assert.IsLessThan(10_000, sw.ElapsedMilliseconds);

            var local = new LocalFileBackend();
            var largePath = Path.Combine(dir, "large.txt");
            var text = string.Join("\n", Enumerable.Range(0, 20_000).Select(i => $"line {i} value token{i % 7}"));
            File.WriteAllText(largePath, text, Encoding.UTF8);
            var entry = new FileEntry("large.txt", largePath, text.Length, FileEntryKind.File, "", null);
            var editor = new FileEditorViewModel(local, entry);
            editor.LoadCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            editor.FindText = "token3";
            editor.ReplaceText = "tokenX";
            sw.Restart();
            var preview = editor.BuildReplaceAllPreview();
            var replaced = editor.ReplaceAllMatches();
            sw.Stop();
            Console.WriteLine($"s4_edit_replace: {sw.ElapsedMilliseconds} ms ({replaced} matches, preview={preview.Count})");
            Assert.IsGreaterThan(0, replaced);
            Assert.IsLessThan(10_000, sw.ElapsedMilliseconds);

            var source = Path.Combine(dir, "small.bin");
            var target = Path.Combine(dir, "small-copy.bin");
            File.WriteAllBytes(source, new byte[256 * 1024]);
            sw.Restart();
            ((IFileBackend)local).UploadAtomicAsync(source, target, null).GetAwaiter().GetResult();
            sw.Stop();
            Console.WriteLine($"s4_small_transfer: {sw.ElapsedMilliseconds} ms");
            Assert.IsTrue(File.Exists(target));
            Assert.IsLessThan(5000, sw.ElapsedMilliseconds);

            var terminal = new Attoy.Terminal.TerminalEmulator(120, 40, 5000);
            var payload = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("\x1b[32mhello world\x1b[0m\r\n", 2000)));
            sw.Restart();
            for (var i = 0; i < 8; i++) terminal.Feed(payload);
            sw.Stop();
            Console.WriteLine($"s4_stream_throughput: {sw.ElapsedMilliseconds} ms ({payload.Length * 8 / 1024} KiB)");
            Assert.IsLessThan(20_000, sw.ElapsedMilliseconds);
            Assert.IsLessThanOrEqualTo(5000, terminal.ScrollbackCount);
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }
}
