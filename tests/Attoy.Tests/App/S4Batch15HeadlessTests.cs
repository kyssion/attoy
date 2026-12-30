using Attoy.Ai;
using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.App.Views;
using Attoy.Core.Hosts;
using Attoy.Import;
using Attoy.Core.Settings;
using Attoy.Terminal;
using Attoy.Infrastructure.Storage;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Attoy.Tests.App;

[TestClass]
[DoNotParallelize]
public sealed class S4Batch15HeadlessTests
{
    private sealed class EchoClient : IAiProviderClient
    {
        public Task<AiChatResponse> CompleteAsync(AiProvider provider, string? apiKey, IReadOnlyList<AiChatMessage> messages,
            IReadOnlyList<AiToolDefinition>? tools = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AiChatResponse("ok", 1, 1));
    }

    private sealed class ProbeSession : TerminalSessionViewModel
    {
        private readonly string _label;
        public ProbeSession(string label) : base(TerminalPreferences.Default) => _label = label;
        public override string Title => string.IsNullOrWhiteSpace(CustomTitle) ? _label : CustomTitle!;
        public override string Subtitle => "probe";
        public override Task StartAsync() => Task.CompletedTask;
        public override Task SendInputAsync(byte[] data) => Task.CompletedTask;
        public override void Resize(int columns, int rows) { }
        public override void Close() { }
    }

    private sealed class CallbackNotifier : ISystemNotifier
    {
        public List<(string Title, string Body, Action? OnClick)> Calls { get; } = [];
        public void Notify(string title, string body) => Notify(title, body, null);
        public void Notify(string title, string body, Action? onClick) => Calls.Add((title, body, onClick));
    }

    private static void Click(Window window, Control control)
    {
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window);
        Assert.IsNotNull(point, "control is not attached to window");
        window.MouseDown(point.Value, MouseButton.Left);
        window.MouseUp(point.Value, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    [TestMethod]
    public void Headless_notes_page_language_refresh_focus_cycle_and_menu_mnemonics_work()
    {
        var dir = Path.Combine(Path.GetTempPath(), "attoy-s4-b15-ui-notes-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        using var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessTestAppBuilder));
        session.Dispatch(() =>
        {
            using var store = ConfigStore.Open(Path.Combine(dir, "config.db"));
            var settings = new SettingsService(store);
            var services = AppServiceFactory.Create(store, settings, new HostCatalog(store), dir);
            using var vm = new MainWindowViewModel(services, ownsSessionState: false);
            var window = new MainWindow { DataContext = vm };
            window.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();
                Assert.AreEqual(KeyboardNavigationMode.Cycle, KeyboardNavigation.GetTabNavigation(window));
                var menu = window.GetVisualDescendants().OfType<Menu>().FirstOrDefault();
                Assert.IsNotNull(menu);
                var fileItem = menu.Items.OfType<MenuItem>().First();
                var firstHeader = fileItem.Header as string;
                Assert.IsNotNull(firstHeader);
                Assert.StartsWith("_", firstHeader);
                StringAssert.Contains(firstHeader, "文件");

                vm.SelectCommand.Execute("notes");
                Dispatcher.UIThread.RunJobs();
                var notesView = window.GetVisualDescendants().OfType<NotesPanelView>().FirstOrDefault();
                Assert.IsNotNull(notesView);
                var page = AssertNotesPage(vm.CurrentPage);
                var saveButton = window.GetVisualDescendants().OfType<Button>()
                    .FirstOrDefault(b => ReferenceEquals(b.Command, page.SaveCommand));
                Assert.IsNotNull(saveButton);
                Assert.AreEqual("保存", saveButton.Content as string);
                Assert.IsTrue(window.GetVisualDescendants().OfType<Button>()
                    .Any(b => Avalonia.Automation.AutomationProperties.GetName(b) == "主机"));

                vm.SelectCommand.Execute("settings");
                Dispatcher.UIThread.RunJobs();
                var settingsView = window.GetVisualDescendants().OfType<SettingsPageView>().FirstOrDefault();
                Assert.IsNotNull(settingsView);
                Assert.AreEqual(KeyboardNavigationMode.Cycle, KeyboardNavigation.GetTabNavigation(settingsView));
                var settingsPage = (SettingsPageViewModel)vm.CurrentPage;
                var settingsTextsBefore = window.GetVisualDescendants().OfType<TextBlock>()
                    .Where(t => t.IsEffectivelyVisible).Select(t => t.Text).Where(t => !string.IsNullOrWhiteSpace(t)).ToList();
                settingsPage.SelectedLanguage = settingsPage.LanguageOptions.Single(o => o.Value == "en");
                Dispatcher.UIThread.RunJobs();
                var settingsTextsAfter = window.GetVisualDescendants().OfType<TextBlock>()
                    .Where(t => t.IsEffectivelyVisible).Select(t => t.Text).Where(t => !string.IsNullOrWhiteSpace(t)).ToList();
                Assert.IsNotEmpty(settingsTextsBefore);
                Assert.IsTrue(settingsTextsBefore.Any(text => !settingsTextsAfter.Contains(text)), "language switch did not refresh visible settings controls");
                Assert.IsFalse(settingsTextsAfter.Any(text => (text ?? string.Empty).StartsWith("ui.", StringComparison.Ordinal)));
                Assert.AreEqual("Save", LocalizationManager.Instance["notes.save"]);
                StringAssert.Contains(fileItem.Header as string ?? string.Empty, "File");
                Assert.AreEqual("Notes", vm.NavItems.Single(i => i.Id == "notes").Title);

                vm.SelectCommand.Execute("notes");
                Dispatcher.UIThread.RunJobs();
                saveButton = window.GetVisualDescendants().OfType<Button>()
                    .FirstOrDefault(b => ReferenceEquals(b.Command, page.SaveCommand));
                Assert.IsNotNull(saveButton);
                Assert.AreEqual("Save", saveButton.Content as string);
                var frame = window.CaptureRenderedFrame();
                Assert.IsNotNull(frame);
                Assert.IsGreaterThan(0, frame.PixelSize.Width);
            }
            finally
            {
                LocalizationManager.Instance.SetLanguage("zh-CN");
                window.Close();
            }
        }, CancellationToken.None);
        try { Directory.Delete(dir, true); } catch (IOException) { }
    }

    private static NotesPanelViewModel AssertNotesPage(object page)
    {
        var notes = page as NotesPanelViewModel;
        Assert.IsNotNull(notes);
        return notes;
    }

    [TestMethod]
    public void Headless_ai_panel_send_click_reaches_client_and_updates_run_state_and_messages()
    {
        var dir = Path.Combine(Path.GetTempPath(), "attoy-s4-b15-ui-ai-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        using var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessTestAppBuilder));
        session.Dispatch(() =>
        {
            using var store = ConfigStore.Open(Path.Combine(dir, "config.db"));
            var settings = new SettingsService(store);
            var catalog = new AiProviderCatalog(store);
            catalog.Add(new AiProvider { Name = "fake", Endpoint = "https://ai.example/v1", Model = "m" });
            LocalizationManager.Instance.SetLanguage("zh-CN");
            var vm = new AiAssistantViewModel(catalog, null, new EchoClient(), settings: settings);
            var view = new AiAssistantView { DataContext = vm };
            var window = new Window { Width = 760, Height = 620, Content = view };
            window.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();
                vm.InputText = "hello from headless";
                Dispatcher.UIThread.RunJobs();
                var send = window.GetVisualDescendants().OfType<Button>()
                    .FirstOrDefault(b => ReferenceEquals(b.Command, vm.SendCommand));
                Assert.IsNotNull(send);
                Assert.IsTrue(send.IsEffectivelyEnabled);
                Click(window, send);
                for (var i = 0; i < 100 && !vm.Messages.Any(m => m.Content == "ok"); i++)
                {
                    Dispatcher.UIThread.RunJobs();
                    Thread.Sleep(10);
                }
                Assert.IsTrue(vm.Messages.Any(m => m.IsUser && m.Content == "hello from headless"));
                Assert.IsTrue(vm.Messages.Any(m => !m.IsUser && m.Content == "ok"));
                Assert.AreEqual("空闲", vm.RunState);
                var frame = window.CaptureRenderedFrame();
                Assert.IsNotNull(frame);
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);
        try { Directory.Delete(dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public void Headless_color_picker_accepts_click_file_panel_toolbar_renders_and_detached_window_redocks()
    {
        var dir = Path.Combine(Path.GetTempPath(), "attoy-s4-b15-ui-controls-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        using var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessTestAppBuilder));
        session.Dispatch(() =>
        {
            using var store = ConfigStore.Open(Path.Combine(dir, "config.db"));
            var settings = new SettingsService(store);
            LocalizationManager.Instance.SetLanguage("zh-CN");

            var dialog = new ColorPickerDialog("选择颜色", "#112233");
            dialog.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();
                var hex = dialog.GetVisualDescendants().OfType<TextBox>().FirstOrDefault();
                Assert.IsNotNull(hex);
                hex.Text = "#445566";
                Dispatcher.UIThread.RunJobs();
                var ok = dialog.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.IsDefault);
                Assert.IsNotNull(ok);
                Click(dialog, ok);
                Assert.IsFalse(dialog.IsVisible);
            }
            finally
            {
                if (dialog.IsVisible) dialog.Close();
            }

            var panel = new FilePanelViewModel(localInitialPath: dir) { Toolbar = new ToolbarDockController(settings) };
            var panelView = new FilePanelView { DataContext = panel };
            var panelWindow = new Window { Width = 520, Height = 680, Content = panelView };
            panelWindow.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();
                var buttons = panelWindow.GetVisualDescendants().OfType<Button>()
                    .Where(b => b.DataContext is ToolbarItemState)
                    .ToList();
                Assert.HasCount(6, buttons);
                Assert.IsTrue(buttons.All(b => b.IsEffectivelyVisible));
                var remote = buttons.Single(b => ((ToolbarItemState)b.DataContext!).Id == "sftp.remote");
                Click(panelWindow, remote);
                Assert.IsFalse(panel.ShowLocal);
                Assert.IsTrue(panel.IsRemoteVisible);
                var frame = panelWindow.CaptureRenderedFrame();
                Assert.IsNotNull(frame);
            }
            finally
            {
                panelWindow.Close();
            }

            var redocked = 0;
            var detached = new DetachedPanelWindow("笔记", new TextBlock { Text = "content" }, () => redocked++);
            detached.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();
                var back = detached.GetVisualDescendants().OfType<Button>().First(b => (b.Content as string) == "返回停靠");
                Click(detached, back);
                Assert.AreEqual(1, redocked);
                Assert.IsFalse(detached.IsVisible);
            }
            finally
            {
                if (detached.IsVisible) detached.Close();
            }
        }, CancellationToken.None);
        try { Directory.Delete(dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public void Headless_keyboard_shortcut_palette_focus_menu_mnemonics_and_accessible_names_work()
    {
        var dir = Path.Combine(Path.GetTempPath(), "attoy-s4-b16-ui-shortcuts-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        using var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessTestAppBuilder));
        session.Dispatch(() =>
        {
            using var store = ConfigStore.Open(Path.Combine(dir, "config.db"));
            var settings = new SettingsService(store);
            var services = AppServiceFactory.Create(store, settings, new HostCatalog(store), dir);
            using var vm = new MainWindowViewModel(services, ownsSessionState: false);
            var window = new MainWindow { DataContext = vm };
            window.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();
                var menu = window.GetVisualDescendants().OfType<Menu>().First();
                foreach (var item in menu.Items.OfType<MenuItem>())
                {
                    Assert.StartsWith("_", item.Header as string ?? string.Empty);
                    foreach (var sub in item.Items.OfType<MenuItem>())
                        Assert.StartsWith("_", sub.Header as string ?? string.Empty);
                }

                var primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                window.KeyPress(Key.P, primary | RawInputModifiers.Shift, PhysicalKey.P, null);
                Dispatcher.UIThread.RunJobs();
                Assert.IsTrue(vm.IsCommandPaletteOpen);
                var focus = window.FocusManager?.GetFocusedElement();
                Assert.IsTrue(focus is TextBox, "command palette search should receive keyboard focus");
                window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                Dispatcher.UIThread.RunJobs();
                Assert.IsFalse(vm.IsCommandPaletteOpen);

                foreach (var page in new[] { "hosts", "settings", "workspaces", "monitor", "session-logs", "keychain", "proxies", "proxy-profiles", "forwards", "known-hosts", "snippets", "notes" })
                {
                    vm.SelectCommand.Execute(page);
                    Dispatcher.UIThread.RunJobs();
                    foreach (var button in window.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible))
                    {
                        var content = button.Content as string;
                        var name = Avalonia.Automation.AutomationProperties.GetName(button);
                        var tip = ToolTip.GetTip(button) as string;
                        Assert.IsTrue(!string.IsNullOrWhiteSpace(content) || !string.IsNullOrWhiteSpace(name) || !string.IsNullOrWhiteSpace(tip),
                            $"unlabeled button on page {page}: {button}");
                    }
                }
                vm.Workspace.CloseAll();
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);
        try { Directory.Delete(dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public void Headless_hosts_import_ui_selector_and_result_rows_refresh()
    {
        var dir = Path.Combine(Path.GetTempPath(), "attoy-s4-b15-ui-hosts-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        using var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessTestAppBuilder));
        session.Dispatch(() =>
        {
            var fixture = Path.Combine(dir, "openssh_config");
            File.WriteAllText(fixture, "Host ui-imported\n  HostName 10.9.8.7\n  User deploy\n  Port 2222\n");
            using var store = ConfigStore.Open(Path.Combine(dir, "config.db"));
            var hosts = new HostCatalog(store);
            var vm = new HostsPageViewModel(hosts, imports: new HostImportService(hosts));
            var view = new HostsPageView { DataContext = vm };
            var window = new Window { Width = 900, Height = 640, Content = view };
            window.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();
                var combo = window.GetVisualDescendants().OfType<ComboBox>().FirstOrDefault();
                Assert.IsNotNull(combo);
                Assert.AreEqual(vm.ImporterOptions.Count, combo.ItemCount);
                vm.SelectedImporterOption = vm.ImporterOptions.Single(o => o.Id == "openssh");
                Dispatcher.UIThread.RunJobs();
                Assert.AreEqual("openssh", (combo.SelectedItem as ImporterOption)?.Id);
                vm.ImportWithOptions("openssh", fixture);
                Dispatcher.UIThread.RunJobs();
                Assert.IsTrue(vm.HasImportStatus);
                Assert.IsTrue(vm.FilteredHosts.Any(h => h.Host.Address == "10.9.8.7"));
                var texts = window.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).Where(t => !string.IsNullOrEmpty(t)).ToList();
                Assert.IsTrue(texts.Any(t => (t ?? string.Empty).Contains("10.9.8.7")), string.Join(" | ", texts.Take(40)));
                Assert.IsNotNull(window.CaptureRenderedFrame());
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);
        try { Directory.Delete(dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public void Headless_system_notification_click_callback_focuses_terminal_and_tab()
    {
        var dir = Path.Combine(Path.GetTempPath(), "attoy-s4-b15-ui-notify-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        using var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessTestAppBuilder));
        session.Dispatch(() =>
        {
            using var store = ConfigStore.Open(Path.Combine(dir, "config.db"));
            var settings = new SettingsService(store);
            var services = AppServiceFactory.Create(store, settings, new HostCatalog(store), dir);
            var notifier = new CallbackNotifier();
            using var vm = new MainWindowViewModel(services, notifier: notifier, ownsSessionState: false);
            var probe = new ProbeSession("bell-tab");
            var tab = vm.Workspace.AddTab(probe);
            vm.SelectCommand.Execute("settings");
            Assert.IsInstanceOfType<SettingsPageViewModel>(vm.CurrentPage);
            vm.Workspace.NotifyBell(probe);
            Assert.HasCount(1, notifier.Calls);
            Assert.IsNotNull(notifier.Calls[0].OnClick);
            notifier.Calls[0].OnClick!.Invoke();
            Dispatcher.UIThread.RunJobs();
            Assert.IsInstanceOfType<TerminalWorkspaceViewModel>(vm.CurrentPage);
            Assert.AreSame(tab, vm.Workspace.SelectedTab);
            Assert.IsFalse(vm.IsToastVisible);
            vm.Workspace.CloseAll();
        }, CancellationToken.None);
        try { Directory.Delete(dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public void Panel_drag_gesture_thresholds_detach_outward_and_redock_when_moved_or_outside()
    {
        Assert.IsTrue(PanelDragGestures.ShouldDetach("right", 100));
        Assert.IsFalse(PanelDragGestures.ShouldDetach("right", -100));
        Assert.IsTrue(PanelDragGestures.ShouldDetach("left", -100));
        Assert.IsFalse(PanelDragGestures.ShouldDetach("left", 100));
        Assert.IsFalse(PanelDragGestures.ShouldDetach(null, 200));
        Assert.IsTrue(PanelDragGestures.ShouldRedock(10, 10, 200, 10, 520, 680));
        Assert.IsTrue(PanelDragGestures.ShouldRedock(10, 10, -1, 10, 520, 680));
        Assert.IsTrue(PanelDragGestures.ShouldRedock(10, 10, 530, 10, 520, 680));
        Assert.IsFalse(PanelDragGestures.ShouldRedock(10, 10, 40, 20, 520, 680));
    }
}
