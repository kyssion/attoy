using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.Core.Hosts;
using Attoy.Core.Settings;
using Attoy.Core.Workspaces;
using Attoy.Infrastructure.Storage;
using Attoy.Protocols.Ssh;

namespace Attoy.Tests.App;

[TestClass]
public sealed class S33WorkspaceLayoutTests
{
    private sealed class FakeSession : TerminalSessionViewModel
    {
        private readonly string _title;
        public FakeSession(string title) : base(TerminalPreferences.Default) => _title = title;
        public override string Title => _title;
        public override string Subtitle => "fake";
        public bool Closed { get; private set; }
        public override Task StartAsync() => Task.CompletedTask;
        public override Task SendInputAsync(byte[] data) => Task.CompletedTask;
        public override void Resize(int columns, int rows) { }
        public override void Close() => Closed = true;
    }

    private static string CreateTempDirectory(string prefix)
    {
        var dir = Path.Combine(Path.GetTempPath(), prefix + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [TestMethod]
    public async Task Workspace_template_layouts_group_panes_and_keep_tabs_for_tabs_layout()
    {
        var temp = CreateTempDirectory("attoy-workspace-layout");
        using var store = ConfigStore.Open(Path.Combine(temp, "config.db"));
        var services = new AppServices(store, new SettingsService(store), new HostCatalog(store), temp);
        var vm = new MainWindowViewModel(services, ownsSessionState: false);
        try
        {
            async Task CheckAsync(WorkspaceLayout layout, int columns, int terminalCount,
                int expectedTabs, TerminalPaneLayout expectedPaneLayout, int expectedPanes)
            {
                vm.Workspace.CloseAll();
                var template = new WorkspaceTemplate
                {
                    Name = "ws-" + layout,
                    Layout = layout,
                    Columns = columns,
                    Terminals = Enumerable.Range(0, terminalCount)
                        .Select(index => new WorkspaceTerminal { LocalShell = "sh", Title = $"{layout}-{index}" })
                        .ToList(),
                };
                await vm.OpenWorkspaceTemplateAsync(template,
                    terminal => Task.FromResult<TerminalSessionViewModel?>(new FakeSession(terminal.Title ?? "x")));
                Assert.HasCount(expectedTabs, vm.Workspace.Tabs, layout.ToString());
                var first = vm.Workspace.Tabs[0];
                Assert.AreEqual(expectedPanes, first.PaneCount, layout.ToString());
                Assert.AreEqual(expectedPaneLayout, first.Layout, layout.ToString());
                Assert.AreEqual(Math.Clamp(columns, 1, 4), first.GridColumns, layout.ToString());
                Assert.AreEqual($"{layout}-0", first.Panes[0].Title, layout.ToString());
                if (expectedTabs > 1)
                {
                    Assert.AreEqual(1, vm.Workspace.Tabs[1].PaneCount);
                    Assert.AreEqual($"{layout}-1", vm.Workspace.Tabs[1].Panes[0].Title);
                }
            }

            await CheckAsync(WorkspaceLayout.Grid, 3, 5, 1, TerminalPaneLayout.Grid, 5);
            await CheckAsync(WorkspaceLayout.SingleColumn, 2, 3, 1, TerminalPaneLayout.SingleColumn, 3);
            await CheckAsync(WorkspaceLayout.MainRight, 2, 3, 1, TerminalPaneLayout.MainRight, 3);
            await CheckAsync(WorkspaceLayout.MainBottom, 3, 4, 1, TerminalPaneLayout.MainBottom, 4);
            await CheckAsync(WorkspaceLayout.Tabs, 2, 3, 3, TerminalPaneLayout.Automatic, 1);
            vm.Workspace.CloseAll();
        }
        finally
        {
            vm.Dispose();
            services.Dispose();
            try { Directory.Delete(temp, true); } catch (IOException) { }
        }
    }

    [TestMethod]
    public void Capture_current_template_preserves_single_tab_layout_and_skips_sensitive()
    {
        var temp = CreateTempDirectory("attoy-workspace-capture");
        using var store = ConfigStore.Open(Path.Combine(temp, "config.db"));
        var services = new AppServices(store, new SettingsService(store), new HostCatalog(store), temp);
        var host = services.Hosts.Add(new Host { Label = "web", Address = "web.example", User = "deploy" });
        var vm = new MainWindowViewModel(services, ownsSessionState: false);
        try
        {
            var local = new LocalTerminalViewModel(TerminalPreferences.Default, new AppLaunchOptions { LocalShell = "zsh", Command = "echo hi" });
            local.Rename("local-term");
            var ssh = new SshTerminalViewModel(host, new SshConnectOptions { Host = host.Address, User = host.User, Port = host.Port });
            ssh.Rename("web-ssh");
            var sensitive = new LocalTerminalViewModel(TerminalPreferences.Default, new AppLaunchOptions { Sensitive = true, LoginProgram = "/bin/sh" });
            vm.Workspace.RestoreTab([local, ssh, sensitive], activePaneIndex: 1, SplitOrientation.Columns,
                isMaximized: false, colorTag: null, isLocked: false, select: true, layout: TerminalPaneLayout.MainBottom, gridColumns: 2);
            var captured = vm.CaptureCurrentWorkspaceTemplate("daily", out var error);
            Assert.IsNotNull(captured, error);
            Assert.AreEqual(WorkspaceLayout.MainBottom, captured.Layout);
            Assert.AreEqual(2, captured.Columns);
            Assert.HasCount(2, captured.Terminals);
            Assert.AreEqual("local-term", captured.Terminals[0].Title);
            Assert.AreEqual("zsh", captured.Terminals[0].LocalShell);
            Assert.AreEqual("echo hi", captured.Terminals[0].Command);
            Assert.AreEqual(host.Id, captured.Terminals[1].HostId);
            Assert.AreEqual("web-ssh", captured.Terminals[1].Title);

            var saved = vm.SaveCurrentWorkspaceTemplate("daily", out error);
            Assert.IsNotNull(saved, error);
            Assert.AreEqual(string.Empty, error);
            Assert.HasCount(1, services.Workspaces.List());
            Assert.HasCount(2, services.Workspaces.List().Single().Terminals);
        }
        finally
        {
            vm.Dispose();
            services.Dispose();
            try { Directory.Delete(temp, true); } catch (IOException) { }
        }
    }

    [TestMethod]
    public void Capture_current_template_maps_tabs_and_rejects_split_tabs_and_sensitive_only()
    {
        var temp = CreateTempDirectory("attoy-workspace-capture-tabs");
        using var store = ConfigStore.Open(Path.Combine(temp, "config.db"));
        var services = new AppServices(store, new SettingsService(store), new HostCatalog(store), temp);
        var vm = new MainWindowViewModel(services, ownsSessionState: false);
        try
        {
            var first = new LocalTerminalViewModel(TerminalPreferences.Default, new AppLaunchOptions { LocalShell = "sh" });
            first.Rename("one");
            var second = new LocalTerminalViewModel(TerminalPreferences.Default, new AppLaunchOptions { LocalShell = "bash" });
            second.Rename("two");
            vm.Workspace.AddTab(first);
            vm.Workspace.AddTab(second);
            var tabs = vm.CaptureCurrentWorkspaceTemplate("tabs-only", out var error);
            Assert.IsNotNull(tabs, error);
            Assert.AreEqual(WorkspaceLayout.Tabs, tabs.Layout);
            Assert.AreEqual(1, tabs.Columns);
            Assert.HasCount(2, tabs.Terminals);
            Assert.AreEqual("one", tabs.Terminals[0].Title);
            Assert.AreEqual("two", tabs.Terminals[1].Title);

            vm.Workspace.CloseAll();
            vm.Workspace.RestoreTab(
            [
                new LocalTerminalViewModel(TerminalPreferences.Default, new AppLaunchOptions { LocalShell = "sh" }),
                new LocalTerminalViewModel(TerminalPreferences.Default, new AppLaunchOptions { LocalShell = "sh" }),
            ], 0, SplitOrientation.Columns, false, null, false, select: false);
            vm.Workspace.AddTab(new LocalTerminalViewModel(TerminalPreferences.Default, new AppLaunchOptions { LocalShell = "sh" }));
            Assert.IsNull(vm.CaptureCurrentWorkspaceTemplate("mixed", out error));
            StringAssert.Contains(error, "多个标签");

            vm.Workspace.CloseAll();
            var sensitive = new LocalTerminalViewModel(TerminalPreferences.Default, new AppLaunchOptions { Sensitive = true, LoginProgram = "/bin/sh" });
            vm.Workspace.AddTab(sensitive);
            Assert.IsNull(vm.CaptureCurrentWorkspaceTemplate("sensitive", out error));
            StringAssert.Contains(error, "敏感");

            var page = new WorkspacesPageViewModel(services.Workspaces, services.Hosts);
            var requested = 0;
            page.CaptureCurrentRequested += () => requested++;
            page.CaptureCurrentCommand.Execute(null);
            Assert.AreEqual(1, requested);
        }
        finally
        {
            vm.Dispose();
            services.Dispose();
            try { Directory.Delete(temp, true); } catch (IOException) { }
        }
    }

    [TestMethod]
    public void Workspace_catalog_reorder_persists_sort_order_and_appends_new_templates()
    {
        var temp = CreateTempDirectory("attoy-workspace-order");
        using var store = ConfigStore.Open(Path.Combine(temp, "config.db"));
        try
        {
            var catalog = new WorkspaceCatalog(store);
            WorkspaceTerminal[] terminal = [new WorkspaceTerminal { LocalShell = "sh" }];
            var beta = catalog.Add(new WorkspaceTemplate { Name = "beta", Terminals = terminal });
            var alpha = catalog.Add(new WorkspaceTemplate { Name = "alpha", Terminals = terminal });
            var gamma = catalog.Add(new WorkspaceTemplate { Name = "gamma", Terminals = terminal });
            CollectionAssert.AreEqual(new[] { "beta", "alpha", "gamma" }, catalog.List().Select(t => t.Name).ToList());
            Assert.AreEqual(0, beta.SortOrder);
            Assert.AreEqual(1, alpha.SortOrder);
            Assert.AreEqual(2, gamma.SortOrder);

            Assert.IsTrue(catalog.Reorder([gamma.Id, alpha.Id, beta.Id]));
            CollectionAssert.AreEqual(new[] { "gamma", "alpha", "beta" }, catalog.List().Select(t => t.Name).ToList());
            Assert.AreEqual(0, catalog.Get(gamma.Id)!.SortOrder);
            Assert.AreEqual(1, catalog.Get(alpha.Id)!.SortOrder);
            Assert.AreEqual(2, catalog.Get(beta.Id)!.SortOrder);
            Assert.IsFalse(catalog.Reorder([gamma.Id, alpha.Id, beta.Id]));

            var delta = catalog.Add(new WorkspaceTemplate { Name = "delta", Terminals = terminal });
            Assert.AreEqual(3, delta.SortOrder);
            CollectionAssert.AreEqual(new[] { "gamma", "alpha", "beta", "delta" }, catalog.List().Select(t => t.Name).ToList());
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch (IOException) { }
        }
    }

    [TestMethod]
    public void Workspace_page_reorders_templates_by_drag_and_move_buttons()
    {
        var temp = CreateTempDirectory("attoy-workspace-page-order");
        using var store = ConfigStore.Open(Path.Combine(temp, "config.db"));
        var services = new AppServices(store, new SettingsService(store), new HostCatalog(store), temp);
        try
        {
            WorkspaceTerminal[] terminal = [new WorkspaceTerminal { LocalShell = "sh" }];
            services.Workspaces.Add(new WorkspaceTemplate { Name = "beta", Terminals = terminal });
            services.Workspaces.Add(new WorkspaceTemplate { Name = "alpha", Terminals = terminal });
            services.Workspaces.Add(new WorkspaceTemplate { Name = "gamma", Terminals = terminal });
            var page = new WorkspacesPageViewModel(services.Workspaces, services.Hosts);
            CollectionAssert.AreEqual(new[] { "beta", "alpha", "gamma" }, page.Templates.Select(t => t.Name).ToList());

            Assert.IsTrue(page.MoveTemplate(page.Templates[0], page.Templates[2]));
            CollectionAssert.AreEqual(new[] { "alpha", "gamma", "beta" }, page.Templates.Select(t => t.Name).ToList());
            Assert.AreEqual("beta", page.SelectedTemplate!.Name);
            StringAssert.Contains(page.StatusMessage, "调整模板顺序");

            page.MoveSelectedUpCommand.Execute(null);
            CollectionAssert.AreEqual(new[] { "alpha", "beta", "gamma" }, page.Templates.Select(t => t.Name).ToList());
            page.MoveSelectedDownCommand.Execute(null);
            CollectionAssert.AreEqual(new[] { "alpha", "gamma", "beta" }, page.Templates.Select(t => t.Name).ToList());
            CollectionAssert.AreEqual(new[] { "alpha", "gamma", "beta" },
                services.Workspaces.List().Select(t => t.Name).ToList());
        }
        finally
        {
            services.Dispose();
            try { Directory.Delete(temp, true); } catch (IOException) { }
        }
    }

    [TestMethod]
    public async Task Workspace_page_opens_unsaved_draft_layout_without_creating_template()
    {
        var temp = CreateTempDirectory("attoy-workspace-draft");
        using var store = ConfigStore.Open(Path.Combine(temp, "config.db"));
        var services = new AppServices(store, new SettingsService(store), new HostCatalog(store), temp);
        var vm = new MainWindowViewModel(services, ownsSessionState: false);
        try
        {
            var page = new WorkspacesPageViewModel(services.Workspaces, services.Hosts);
            WorkspaceTemplate? draft = null;
            var drafts = 0;
            page.OpenDraftRequested += template => { draft = template; drafts++; };
            page.BeginNewCommand.Execute(null);
            page.Name = "";
            page.SelectedLayout = page.LayoutOptions.First(o => o.Value == WorkspaceLayout.MainRight);
            page.ColumnsText = "2";
            page.SelectedTarget = page.TargetOptions.First(o => o.Value == "local");
            page.LocalShell = "sh";
            page.TerminalTitle = "one";
            page.AddTerminalCommand.Execute(null);
            page.TerminalTitle = "two";
            page.AddTerminalCommand.Execute(null);
            page.OpenDraftCommand.Execute(null);
            Assert.AreEqual(1, drafts);
            Assert.IsNotNull(draft);
            Assert.AreEqual(string.Empty, draft.Id);
            Assert.AreEqual("临时工作区", draft.Name);
            Assert.AreEqual(WorkspaceLayout.MainRight, draft.Layout);
            Assert.HasCount(2, draft.Terminals);
            StringAssert.Contains(page.StatusMessage, "临时打开");
            Assert.IsEmpty(services.Workspaces.List());

            page.Name = "draft-name";
            page.OpenDraftCommand.Execute(null);
            Assert.AreEqual(2, drafts);
            Assert.AreEqual("draft-name", draft!.Name);
            var savedDraft = draft;

            page.BeginNewCommand.Execute(null);
            draft = null;
            page.OpenDraftCommand.Execute(null);
            Assert.IsNull(draft);
            Assert.IsTrue(page.HasError);
            StringAssert.Contains(page.ErrorMessage, "至少添加");

            await vm.OpenWorkspaceTemplateAsync(savedDraft,
                terminal => Task.FromResult<TerminalSessionViewModel?>(new FakeSession(terminal.Title ?? "x")));
            Assert.HasCount(1, vm.Workspace.Tabs);
            Assert.AreEqual(TerminalPaneLayout.MainRight, vm.Workspace.Tabs[0].Layout);
            Assert.HasCount(2, vm.Workspace.Tabs[0].Panes);
            Assert.IsEmpty(services.Workspaces.List());
            vm.Workspace.CloseAll();
        }
        finally
        {
            vm.Dispose();
            services.Dispose();
            try { Directory.Delete(temp, true); } catch (IOException) { }
        }
    }

    [TestMethod]
    public async Task Workspace_layout_and_pane_order_survive_session_capture_and_restore()
    {
        var temp = CreateTempDirectory("attoy-workspace-restore");
        using var store = ConfigStore.Open(Path.Combine(temp, "config.db"));
        var services = new AppServices(store, new SettingsService(store), new HostCatalog(store), temp);
        var vm = new MainWindowViewModel(services, ownsSessionState: false);
        try
        {
            var sessions = new List<TerminalSessionViewModel>();
            foreach (var title in new[] { "a", "b", "c", "d" })
            {
                var session = new LocalTerminalViewModel(TerminalPreferences.Default, new AppLaunchOptions
                {
                    Directory = temp,
                    LocalShell = "sh",
                });
                session.Rename(title);
                sessions.Add(session);
            }
            vm.Workspace.RestoreTab(sessions, activePaneIndex: 2, SplitOrientation.Columns, isMaximized: false,
                colorTag: "blue", isLocked: false, select: true, columnRatio: 0.4, rowRatio: 0.6,
                layout: TerminalPaneLayout.MainBottom, gridColumns: 3);
            var captured = vm.Workspace.CaptureSessionState();
            Assert.HasCount(1, captured.Tabs);
            Assert.AreEqual("MainBottom", captured.Tabs[0].Layout);
            Assert.AreEqual(3, captured.Tabs[0].GridColumns);
            Assert.AreEqual(2, captured.Tabs[0].ActivePaneIndex);
            Assert.HasCount(4, captured.Tabs[0].Panes);

            vm.Workspace.CloseAll();
            var restoredCount = await vm.ApplySessionStateAsync(captured,
                pane => new FakeSession(pane.Title ?? "x"));
            Assert.AreEqual(1, restoredCount);
            var restored = vm.Workspace.Tabs.Single();
            Assert.AreEqual(TerminalPaneLayout.MainBottom, restored.Layout);
            Assert.AreEqual(3, restored.GridColumns);
            Assert.AreEqual(4, restored.PaneCount);
            Assert.AreEqual("c", restored.ActiveSession!.Title);
            vm.Workspace.CloseAll();
        }
        finally
        {
            vm.Dispose();
            services.Dispose();
            try { Directory.Delete(temp, true); } catch (IOException) { }
        }
    }
}
