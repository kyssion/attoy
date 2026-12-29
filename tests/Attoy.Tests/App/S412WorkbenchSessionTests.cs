using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.Core.Hosts;
using Attoy.Core.Settings;
using Attoy.Infrastructure.Storage;
using Attoy.Protocols.Ssh;
using Attoy.Terminal;

namespace Attoy.Tests.App;

[TestClass]
public sealed class S412WorkbenchSessionTests
{
    private string _dir = null!;
    private ConfigStore _store = null!;
    private SettingsService _settings = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-s412-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _store = ConfigStore.Open(Path.Combine(_dir, "config.db"));
        _settings = new SettingsService(_store);
    }

    [TestCleanup]
    public void Cleanup()
    {
        _store.Dispose();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public void Toolbar_dock_layout_moves_hides_shows_resets_and_persists_shared_settings()
    {
        var controller = new ToolbarDockController(_settings);
        Assert.IsTrue(controller.IsVisible("files"));
        CollectionAssert.Contains(controller.TopLeftItems.Select(i => i.Id).ToList(), "new-tab");
        Assert.IsTrue(controller.Move("files", "left-bottom"));
        Assert.IsTrue(controller.IsVisible("files"));
        CollectionAssert.Contains(controller.LeftBottomItems.Select(i => i.Id).ToList(), "files");
        Assert.IsTrue(controller.Hide("monitor"));
        Assert.IsFalse(controller.IsVisible("monitor"));
        controller.SetIconSize("large");
        controller.SetTerminalToolbarPosition("left");
        Assert.IsFalse(string.IsNullOrWhiteSpace(_settings.GetString("toolbar_layout")));

        var reloaded = new ToolbarDockController(_settings);
        Assert.AreEqual("left-bottom", reloaded.Find("files")!.Zone);
        Assert.IsFalse(reloaded.IsVisible("monitor"));
        Assert.AreEqual("large", reloaded.IconSize);
        Assert.AreEqual("left", reloaded.TerminalToolbarPosition);
        Assert.IsFalse(reloaded.Move("files", "invalid"));
        Assert.IsTrue(reloaded.LastError.Contains("无效", StringComparison.Ordinal));

        reloaded.Reset();
        Assert.AreEqual("right-top", reloaded.Find("files")!.Zone);
        Assert.IsTrue(reloaded.IsVisible("monitor"));
        Assert.AreEqual("medium", reloaded.IconSize);

        _settings.Set("toolbar_layout", "{broken");
        var broken = new ToolbarDockController(_settings);
        Assert.IsTrue(broken.IsVisible("files"));
        StringAssert.Contains(broken.LastError, "已恢复默认");
    }

    [TestMethod]
    public void Side_panel_controller_manages_open_close_side_width_detach_and_shared_persistence()
    {
        var controller = new SidePanelController(_settings);
        Assert.HasCount(7, SidePanelController.Definitions);
        Assert.IsFalse(controller.HasActivePanel);
        var actions = new List<string>();
        controller.ActionRequested += (id, _) => actions.Add(id);
        Assert.IsTrue(controller.Open("files", "left"));
        Assert.IsTrue(controller.IsOpen("files"));
        Assert.AreEqual("files", controller.ActiveId);
        Assert.AreEqual("left", controller.Find("files")!.Side);
        controller.SetWidth("files", 9999);
        Assert.AreEqual(760, controller.Find("files")!.Width);
        controller.SwapSide("files");
        Assert.AreEqual("right", controller.Find("files")!.Side);
        controller.Detach("files");
        Assert.IsTrue(controller.Find("files")!.IsDetached);
        controller.Redock("files");
        Assert.IsFalse(controller.Find("files")!.IsDetached);

        controller.Open("ai");
        Assert.IsTrue(controller.IsOpen("ai"));
        Assert.IsFalse(controller.IsOpen("files"));
        controller.Toggle("ai");
        Assert.IsFalse(controller.IsOpen("ai"));
        Assert.IsEmpty(controller.ActiveId);

        var reloaded = new SidePanelController(_settings);
        Assert.IsFalse(reloaded.HasActivePanel);
        reloaded.Open("monitor", "left");
        reloaded.SetWidth("monitor", 400);
        var again = new SidePanelController(_settings);
        Assert.IsTrue(again.IsOpen("monitor"));
        Assert.AreEqual("left", again.Find("monitor")!.Side);
        Assert.AreEqual(400, again.Find("monitor")!.Width);
    }

    private sealed class ProbeSession : TerminalSessionViewModel
    {
        public ProbeSession() : base(TerminalPreferences.Default) { }
        public override string Title => "Probe";
        public override string Subtitle => "fake";
        public bool Closed { get; private set; }
        public void ReceiveOutput(byte[] data) => FeedAndRedraw(data);
        public void MarkInput() => NoteInputSent();
        public void End(int? exitCode = 0) => NotifySessionEnded(exitCode);
        public override Task StartAsync() => Task.CompletedTask;
        public override Task SendInputAsync(byte[] data) => Task.CompletedTask;
        public override void Resize(int columns, int rows) { }
        public override void Close() => Closed = true;
    }

    [TestMethod]
    public void Terminal_session_tracks_status_light_latency_end_event_and_tab_grouping()
    {
        var session = new ProbeSession();
        Assert.IsTrue(session.IsWaitingForOutput);
        Assert.IsFalse(session.HasReceivedOutput);
        Assert.IsFalse(session.IsDisconnected);
        Assert.AreEqual("等待首输出", session.StatusLightTooltip);
        session.ShowLatency = true;
        session.MarkInput();
        session.ReceiveOutput("ok"u8.ToArray());
        Assert.IsTrue(session.HasReceivedOutput);
        Assert.IsFalse(session.IsWaitingForOutput);
        Assert.IsNotNull(session.LatencyMs);
        StringAssert.EndsWith(session.LatencyText, " ms");
        Assert.AreEqual("已收到输出", session.StatusLightTooltip);
        var ended = 0;
        session.SessionEnded += _ => ended++;
        session.End(0);
        Assert.AreEqual(1, ended);
        Assert.AreEqual(0, session.LastExitCode);

        var workspace = new TerminalWorkspaceViewModel(settings: _settings);
        var hostA = new Host { Id = "host-a", Label = "A", Address = "a.example", Port = 22, User = "u", Protocol = HostProtocol.Ssh };
        var hostB = new Host { Id = "host-b", Label = "B", Address = "b.example", Port = 22, User = "u", Protocol = HostProtocol.Ssh };
        var optionsA = new SshConnectOptions { Host = hostA.Address, Port = hostA.Port, User = hostA.User };
        var optionsB = new SshConnectOptions { Host = hostB.Address, Port = hostB.Port, User = hostB.User };
        workspace.AddTab(new SshTerminalViewModel(hostA, optionsA));
        workspace.AddTab(new SshTerminalViewModel(hostA, optionsA));
        workspace.AddTab(new SshTerminalViewModel(hostB, optionsB));
        workspace.ApplyTabSettings(12, false, "rename", "vertical");
        workspace.RefreshTabGrouping();
        Assert.IsTrue(workspace.Tabs[0].ShowGroupHeader);
        Assert.IsFalse(workspace.Tabs[1].ShowGroupHeader);
        Assert.AreEqual(workspace.Tabs[0].ConnectionGroupKey, workspace.Tabs[1].ConnectionGroupKey);
        Assert.AreNotEqual(workspace.Tabs[0].ConnectionGroupKey, workspace.Tabs[2].ConnectionGroupKey);
        Assert.IsTrue(workspace.Tabs[2].ShowGroupHeader);
        Assert.IsFalse(workspace.Tabs[0].Panes[0].Session.IsDisconnected);

        var preset = workspace.SelectedTab;
        workspace.ToggleVerticalTabCollapseCommand.Execute(null);
        Assert.IsTrue(workspace.IsVerticalTabStripCollapsed);
        workspace.ToggleVerticalTabCollapseCommand.Execute(null);
        Assert.IsFalse(workspace.IsVerticalTabStripCollapsed);

        workspace.CloseSelectedPaneCommand.Execute(null);
        workspace.CloseAll();
    }

    [TestMethod]
    public void Toolbar_and_panel_commands_are_available_on_workspace_viewmodel()
    {
        var workspace = new TerminalWorkspaceViewModel(settings: _settings);
        workspace.SelectedToolbarItem = workspace.Toolbar.Find("processes");
        workspace.SelectedToolbarZone = "bottom-right";
        workspace.MoveSelectedToolbarItemCommand.Execute(null);
        Assert.AreEqual("bottom-right", workspace.Toolbar.Find("processes")!.Zone);
        workspace.HideSelectedToolbarItemCommand.Execute(null);
        Assert.IsFalse(workspace.Toolbar.IsVisible("processes"));
        workspace.ShowSelectedToolbarItemCommand.Execute(null);
        Assert.IsTrue(workspace.Toolbar.IsVisible("processes"));
        workspace.ToggleToolbarEditorCommand.Execute(null);
        Assert.IsTrue(workspace.IsToolbarEditorOpen);
        workspace.ResetToolbarLayoutCommand.Execute(null);
        Assert.AreEqual("right-top", workspace.Toolbar.Find("processes")!.Zone);
        workspace.RefreshTabGrouping();
    }
}
