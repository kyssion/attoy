using Attoy.App.Services;
using Attoy.App.Views;
using Attoy.App.ViewModels;
using Attoy.Core.Hosts;
using Attoy.Core.Settings;
using Attoy.Infrastructure.Storage;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Attoy.Tests.App;

[TestClass]
[DoNotParallelize]
public sealed class S4Batch18HeadlessTests
{
    private static string DescribeControl(Control control)
    {
        var content = control switch
        {
            ContentControl contentControl => contentControl.Content as string,
            MenuItem item => item.Header as string,
            TextBlock text => text.Text,
            _ => null,
        };
        return $"{control.GetType().Name}(name='{AutomationProperties.GetName(control)}', content='{content}', tip='{ToolTip.GetTip(control)}', dc='{control.DataContext?.GetType().Name}')";
    }

    private static bool HasAccessibleLabel(Control control)
    {
        if (!string.IsNullOrWhiteSpace(AutomationProperties.GetName(control))) return true;
        if (ToolTip.GetTip(control) is string { Length: > 0 }) return true;
        var content = control switch
        {
            ContentControl cc => cc.Content as string,
            MenuItem item => item.Header as string,
            _ => null,
        };
        if (!string.IsNullOrWhiteSpace(content)) return true;
        if (control is TextBox textBox)
        {
            var placeholder = control.GetType().GetProperty("PlaceholderText")?.GetValue(control) as string;
            if (!string.IsNullOrWhiteSpace(placeholder) || !string.IsNullOrWhiteSpace(textBox.PlaceholderText)) return true;
        }
        return false;
    }

    [TestMethod]
    public void Headless_all_pages_expose_accessible_labels_keyboard_focus_high_contrast_scaling_and_three_languages()
    {
        var dir = Path.Combine(Path.GetTempPath(), "attoy-s4-b18-ui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        using var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessTestAppBuilder));
        session.Dispatch(() =>
        {
            using var store = ConfigStore.Open(Path.Combine(dir, "config.db"));
            var settings = new SettingsService(store);
            var services = AppServiceFactory.Create(store, settings, new HostCatalog(store), dir);
            LocalizationManager.Instance.SetLanguage("zh-CN");
            using var vm = new MainWindowViewModel(services, ownsSessionState: false);
            var window = new MainWindow { DataContext = vm, Width = 1180, Height = 760 };
            window.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();
                var unlabeled = new List<string>();
                foreach (var page in new[] { "hosts", "terminal", "workspaces", "monitor", "session-logs", "keychain", "proxies", "proxy-profiles", "forwards", "known-hosts", "snippets", "notes", "settings" })
                {
                    vm.SelectCommand.Execute(page);
                    Dispatcher.UIThread.RunJobs();
                    if (page == "settings")
                    {
                        var settingsPage = (SettingsPageViewModel)vm.CurrentPage;
                        foreach (var category in settingsPage.Categories.ToList())
                        {
                            settingsPage.SelectCategoryCommand.Execute(category);
                            Dispatcher.UIThread.RunJobs();
                            CollectUnlabeled(window, page + "/" + category.Id, unlabeled);
                        }
                    }
                    else
                    {
                        CollectUnlabeled(window, page, unlabeled);
                    }
                }
                Assert.IsEmpty(unlabeled, "unlabeled focusable controls:\n" + string.Join("\n", unlabeled.Take(80)));

                // Keyboard Tab traversal must move focus through multiple distinct controls.
                vm.SelectCommand.Execute("hosts");
                Dispatcher.UIThread.RunJobs();
                var first = window.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(t => t.IsEffectivelyVisible);
                Assert.IsNotNull(first);
                first.Focus();
                Dispatcher.UIThread.RunJobs();
                var visited = new HashSet<object>();
                for (var i = 0; i < 12; i++)
                {
                    window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
                    Dispatcher.UIThread.RunJobs();
                    if (window.FocusManager?.GetFocusedElement() is { } focus) visited.Add(focus);
                }
                Assert.IsGreaterThanOrEqualTo(2, visited.Count, "Tab traversal did not move across controls");

                foreach (var page in new[] { "hosts", "terminal", "workspaces", "monitor", "session-logs", "keychain", "proxies", "proxy-profiles", "forwards", "known-hosts", "snippets", "notes", "settings" })
                {
                    vm.SelectCommand.Execute(page);
                    Dispatcher.UIThread.RunJobs();
                    var candidates = window.GetVisualDescendants().OfType<Control>()
                        .Where(control => control.IsEffectivelyVisible && control.Focusable &&
                            control is Button or TextBox or ComboBox or CheckBox or ToggleButton)
                        .ToList();
                    if (candidates.Count < 2) continue;
                    candidates[0].Focus();
                    Dispatcher.UIThread.RunJobs();
                    var pageVisited = new HashSet<object>();
                    for (var i = 0; i < Math.Min(12, candidates.Count + 2); i++)
                    {
                        window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
                        Dispatcher.UIThread.RunJobs();
                        if (window.FocusManager?.GetFocusedElement() is { } focused) pageVisited.Add(focused);
                    }
                    Assert.IsGreaterThanOrEqualTo(Math.Min(3, candidates.Count), pageVisited.Count,
                        $"Tab traversal stalled on page {page}");
                }

                // Light/dark theme and compact/wide layouts still render non-blank frames.
                var originalVariant = Application.Current!.RequestedThemeVariant;
                foreach (var variant in new[] { ThemeVariant.Dark, ThemeVariant.Light })
                {
                    Application.Current.RequestedThemeVariant = variant;
                    Dispatcher.UIThread.RunJobs();
                    window.Width = 900;
                    window.Height = 600;
                    Dispatcher.UIThread.RunJobs();
                    var frame = window.CaptureRenderedFrame();
                    Assert.IsNotNull(frame);
                    Assert.IsGreaterThan(0, frame.PixelSize.Width);
                    Assert.IsGreaterThan(0, frame.PixelSize.Height);
                    Assert.IsGreaterThan(0.05, NonBlankRatio(frame), "blank frame in " + variant);
                }
                Application.Current.RequestedThemeVariant = originalVariant;
                window.Width = 1180;
                window.Height = 760;

                // All three languages update visible text without unresolved resource keys.
                foreach (var language in new[] { "en", "zh-TW", "zh-CN" })
                {
                    vm.SelectCommand.Execute("settings");
                    Dispatcher.UIThread.RunJobs();
                    var settingsPage = (SettingsPageViewModel)vm.CurrentPage;
                    settingsPage.SelectedLanguage = settingsPage.LanguageOptions.Single(option => option.Value == language);
                    Dispatcher.UIThread.RunJobs();
                    var texts = window.GetVisualDescendants().OfType<TextBlock>()
                        .Where(text => text.IsEffectivelyVisible && !string.IsNullOrWhiteSpace(text.Text))
                        .Select(text => text.Text!).ToList();
                    Assert.IsNotEmpty(texts);
                    Assert.IsFalse(texts.Any(text => text.StartsWith("ui.", StringComparison.Ordinal) || text.StartsWith("settings.", StringComparison.Ordinal)),
                        "unresolved localization key in " + language);
                    var expectedCategory = language == "en" ? "General" : language == "zh-TW" ? "一般" : "通用";
                    Assert.AreEqual(expectedCategory, settingsPage.Categories.Single(category => category.Id == "general").Title);
                    Assert.AreEqual(language == "en" ? "Dark" : "深色", settingsPage.ThemeOptions.Single(option => option.Value == "dark").Label);
                    var frame = window.CaptureRenderedFrame();
                    Assert.IsNotNull(frame);
                    Assert.IsGreaterThan(0.05, NonBlankRatio(frame), "blank frame in " + language);
                }
                vm.Workspace.CloseAll();
            }
            finally
            {
                LocalizationManager.Instance.SetLanguage("zh-CN");
                window.Close();
            }
        }, CancellationToken.None);
        try { Directory.Delete(dir, true); } catch (IOException) { }
    }

    private static void CollectUnlabeled(Window window, string context, List<string> unlabeled)
    {
        foreach (var control in window.GetVisualDescendants().OfType<Control>())
        {
            if (!control.IsEffectivelyVisible || !control.Focusable) continue;
            if (control is MenuItem or Menu or ScrollViewer or ListBox or TextBlock) { if (control is not MenuItem) continue; }
            if (control is Button or CheckBox or RadioButton or ToggleButton or TextBox or ComboBox or MenuItem or Slider)
            {
                if (!HasAccessibleLabel(control)) unlabeled.Add($"{context}: {DescribeControl(control)}");
            }
        }
    }

    private static double NonBlankRatio(Avalonia.Media.Imaging.WriteableBitmap frame)
    {
        using var fb = frame.Lock();
        var width = fb.Size.Width; var height = fb.Size.Height; var stride = fb.RowBytes;
        if (width <= 0 || height <= 0) return 0;
        var bytes = new byte[stride * height];
        System.Runtime.InteropServices.Marshal.Copy(fb.Address, bytes, 0, bytes.Length);
        long varied = 0;
        var background = (bytes[0], bytes[1], bytes[2]);
        for (var y = 0; y < height; y += 8)
        {
            var row = y * stride;
            for (var x = 0; x < width; x += 8)
            {
                var offset = row + x * 4;
                if ((bytes[offset], bytes[offset + 1], bytes[offset + 2]) != background) varied++;
            }
        }
        return (double)varied / Math.Max(1, (height / 8 + 1) * (width / 8 + 1));
    }
}
