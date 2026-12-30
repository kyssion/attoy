using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.App.Views;
using Attoy.Core.Hosts;
using Attoy.Core.Settings;
using Attoy.Infrastructure.Storage;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Attoy.Terminal;
using Avalonia.Threading;
using Avalonia.VisualTree;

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
            var swStartup = Stopwatch.StartNew();
            var window = new MainWindow { DataContext = vm };
            window.Show();
            var firstFrame = window.CaptureRenderedFrame();
            swStartup.Stop();
            Assert.IsNotNull(firstFrame);
            Console.WriteLine($"s4_first_window_render: {swStartup.ElapsedMilliseconds} ms");
            Assert.IsLessThan(10_000, swStartup.ElapsedMilliseconds);
            var memory = GC.GetTotalMemory(forceFullCollection: false);
            Console.WriteLine($"s4_memory_after_window: {memory / (1024 * 1024)} MiB");
            Assert.IsLessThan(768L * 1024 * 1024, memory);
            try
            {
                var baselineDir = Path.Combine(FindRepositoryRoot(), "tests", "Attoy.Tests", "VisualBaselines");
                Directory.CreateDirectory(baselineDir);
                var frames = new List<(string Name, int Width, int Height, string Signature)>();
                void Capture(string name)
                {
                    var frame = window.CaptureRenderedFrame();
                    Assert.IsNotNull(frame);
                    if (Environment.GetEnvironmentVariable("ATTOY_WRITE_BASELINES") == "1")
                        frame.Save(Path.Combine(baselineDir, name + ".png"), PngBitmapEncoderOptions.Default);
                    frames.Add((name, frame.PixelSize.Width, frame.PixelSize.Height, ComputeSignature(frame)));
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
                foreach (var (name, width, height, signature) in frames)
                {
                    Assert.IsGreaterThan(5.0, SignatureSpread(signature), "rendered frame appears blank: " + name);
                    var path = Path.Combine(baselineDir, name + ".txt");
                    var pngPath = Path.Combine(baselineDir, name + ".png");
                    if (Environment.GetEnvironmentVariable("ATTOY_WRITE_BASELINES") == "1")
                    {
                        File.WriteAllText(path, $"{name}: {width}x{height}\nsig: {signature}\n");
                    }
                    Assert.IsTrue(File.Exists(path), "missing visual baseline " + path);
                    var lines = File.ReadAllText(path).Split('\n', StringSplitOptions.RemoveEmptyEntries);
                    StringAssert.Contains(lines[0], $"{width}x{height}");
                    if (lines.Length > 1 && lines[1].StartsWith("sig: ", StringComparison.Ordinal))
                        Assert.IsLessThanOrEqualTo(24.0, SignatureDistance(lines[1][5..], signature), "visual baseline drift: " + name);
                    Assert.IsTrue(File.Exists(pngPath), "missing visual PNG baseline " + pngPath);
                }
            }
            finally { window.Close(); }
        }, CancellationToken.None);
        try { Directory.Delete(dir, true); } catch (IOException) { }

    }

    private static string ComputeSignature(WriteableBitmap frame)
    {
        using var fb = frame.Lock();
        var width = fb.Size.Width;
        var height = fb.Size.Height;
        var stride = fb.RowBytes;
        if (width <= 0 || height <= 0 || stride <= 0) return string.Empty;
        var bytes = new byte[stride * height];
        Marshal.Copy(fb.Address, bytes, 0, bytes.Length);
        var builder = new StringBuilder();
        const int cols = 16;
        const int rows = 10;
        for (var gy = 0; gy < rows; gy++)
        {
            for (var gx = 0; gx < cols; gx++)
            {
                var x0 = gx * width / cols;
                var x1 = Math.Max(x0 + 1, (gx + 1) * width / cols);
                var y0 = gy * height / rows;
                var y1 = Math.Max(y0 + 1, (gy + 1) * height / rows);
                long sum = 0;
                var count = 0;
                for (var y = y0; y < y1; y += 2)
                {
                    var row = y * stride;
                    for (var x = x0; x < x1; x += 2)
                    {
                        var offset = row + x * 4;
                        sum += (bytes[offset] + bytes[offset + 1] + bytes[offset + 2]) / 3;
                        count++;
                    }
                }
                var average = count == 0 ? 0 : (int)(sum / count);
                builder.Append(average.ToString("X2"));
            }
        }
        return builder.ToString();
    }

    private static double SignatureSpread(string signature)
    {
        var values = ParseSignature(signature);
        if (values.Length == 0) return 0;
        var mean = values.Average();
        return Math.Sqrt(values.Sum(value => (value - mean) * (value - mean)) / values.Length);
    }

    private static double SignatureDistance(string expected, string actual)
    {
        var left = ParseSignature(expected);
        var right = ParseSignature(actual);
        if (left.Length == 0 || right.Length == 0) return 255;
        var length = Math.Min(left.Length, right.Length);
        var sum = 0;
        for (var i = 0; i < length; i++) sum += Math.Abs(left[i] - right[i]);
        var penalty = Math.Abs(left.Length - right.Length) * 4;
        return sum / (double)length + penalty;
    }

    private static int[] ParseSignature(string signature)
    {
        var clean = (signature ?? string.Empty).Trim();
        if (clean.Length < 2 || clean.Length % 2 != 0) return [];
        var values = new int[clean.Length / 2];
        for (var i = 0; i < values.Length; i++)
        {
            if (!int.TryParse(clean.AsSpan(i * 2, 2), System.Globalization.NumberStyles.HexNumber, null, out values[i])) return [];
        }
        return values;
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
    public void Headless_theme_palette_settings_locate_and_diagnostics_preview_work()
    {
        var dir = Path.Combine(Path.GetTempPath(), "attoy-s4-ui-b14-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        using var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessTestAppBuilder));
        session.Dispatch(() =>
        {
            using var store = ConfigStore.Open(Path.Combine(dir, "config.db"));
            var settings = new SettingsService(store);
            var baseTheme = ThemeCatalog.FromTerminalScheme(TerminalSchemes.DefaultDark, "PaletteTest", "custom-palette");
            var custom = baseTheme with
            {
                Ui = new UiThemePalette("#010203", "#040506", "#070809", "#0A0B0C", "#0D0E0F",
                    "#101112", "#131415", "#161718", "#191A1B", "#1C1D1E"),
            };
            Assert.IsTrue(ThemeCatalog.SaveCustomThemes(settings, [custom]));
            settings.Set("custom_theme_active", custom.Id);
            settings.Set("theme", "custom");
            settings.Set("theme_corner_radius", 14);
            var services = new AppServices(store, settings, new HostCatalog(store), dir);
            using var vm = new MainWindowViewModel(services, ownsSessionState: false);
            var window = new MainWindow { DataContext = vm };
            window.Show();
            try
            {
                vm.ApplyAppearanceSettings();
                var app = Application.Current;
                Assert.IsNotNull(app);
                Assert.AreEqual(Color.Parse("#131415"), ((SolidColorBrush)app.Resources["SystemControlHighlightListLowBrush"]!).Color);
                Assert.AreEqual(Color.Parse("#161718"), ((SolidColorBrush)app.Resources["SystemControlHighlightListMediumBrush"]!).Color);
                Assert.AreEqual(Color.Parse("#191A1B"), ((SolidColorBrush)app.Resources["SystemControlBackgroundListMediumBrush"]!).Color);
                Assert.AreEqual(Color.Parse("#1C1D1E"), ((SolidColorBrush)app.Resources["SystemControlBackgroundListLowBrush"]!).Color);
                Assert.AreEqual(new CornerRadius(14), app.Resources["ControlCornerRadius"]);
                Assert.AreEqual(new CornerRadius(14), app.Resources["OverlayCornerRadius"]);

                vm.SelectCommand.Execute("settings");
                var settingsPage = (SettingsPageViewModel)vm.CurrentPage;
                settingsPage.About.PreviewDiagnosticsCommand.Execute(null);
                StringAssert.Contains(settingsPage.About.DiagnosticsPreviewText, "Attoy Diagnostics Report");
                StringAssert.Contains(settingsPage.About.DiagnosticsCopyStatus, "脱敏");

                var view = window.GetVisualDescendants().OfType<SettingsPageView>().FirstOrDefault();
                Assert.IsNotNull(view);
                settingsPage.SearchQuery = "单词";
                var item = settingsPage.FilteredSettingItems.FirstOrDefault(entry => entry.Key == "terminal_word_delimiters");
                Assert.IsNotNull(item);
                settingsPage.SelectSettingItemCommand.Execute(item);
                Dispatcher.UIThread.RunJobs();
                Assert.AreEqual("terminal_word_delimiters", settingsPage.LocatedSettingKey);
                Assert.AreEqual("terminal", settingsPage.SelectedCategory?.Id);
                Assert.AreEqual("input", settingsPage.TerminalSubpage.Value);
                Assert.IsNotNull(view.FindControl<Control>("TerminalCard"));
                Assert.IsTrue(view.FindControl<Control>("TerminalCard")!.IsVisible);
            }
            finally { window.Close(); }
        }, CancellationToken.None);
        try { Directory.Delete(dir, true); } catch (IOException) { }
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
