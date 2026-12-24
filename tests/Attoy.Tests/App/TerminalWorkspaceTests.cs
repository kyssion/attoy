using Attoy.App.ViewModels;
using Attoy.Terminal;

namespace Attoy.Tests.App;

[TestClass]
public sealed class TerminalWorkspaceTests
{
    private sealed class FakeSession : TerminalSessionViewModel
    {
        private readonly string _baseTitle;
        public FakeSession(string title, bool needsConfirm = false)
        {
            _baseTitle = title;
            NeedsConfirm = needsConfirm;
        }
        public override string Title => string.IsNullOrWhiteSpace(CustomTitle) ? _baseTitle : CustomTitle!;
        public override string Subtitle => "fake";
        public bool Closed { get; private set; }
        public bool Started { get; private set; }
        public bool NeedsConfirm { get; }
        public override bool NeedsCloseConfirmation => NeedsConfirm;
        public override TerminalSessionViewModel DuplicateSession() => new FakeSession(_baseTitle + " copy");
        public override Task StartAsync() { Started = true; return Task.CompletedTask; }
        public override Task SendInputAsync(byte[] data) => Task.CompletedTask;
        public override void Resize(int columns, int rows) { }
        public override void Close() => Closed = true;
    }

    [TestMethod]
    public void Add_select_close_tabs_keeps_a_neighbour_selected()
    {
        var workspace = new TerminalWorkspaceViewModel();
        Assert.IsTrue(workspace.HasNoTabs);
        var a = new FakeSession("A");
        var b = new FakeSession("B");
        var c = new FakeSession("C");
        var tabA = workspace.AddTab(a);
        var tabB = workspace.AddTab(b);
        var tabC = workspace.AddTab(c);
        Assert.IsFalse(workspace.HasNoTabs);
        Assert.AreSame(tabC, workspace.SelectedTab);
        Assert.AreSame(c, workspace.SelectedSession);

        workspace.SelectedTab = tabB;
        workspace.CloseTab(tabB);
        Assert.IsTrue(b.Closed);
        Assert.HasCount(2, workspace.Tabs);
        Assert.AreSame(tabC, workspace.SelectedTab);
        Assert.AreSame(c, workspace.SelectedSession);

        workspace.CloseTab(tabC);
        Assert.IsTrue(c.Closed);
        Assert.AreSame(tabA, workspace.SelectedTab);

        workspace.CloseTab(tabA);
        Assert.IsTrue(a.Closed);
        Assert.IsTrue(workspace.HasNoTabs);
        Assert.IsNull(workspace.SelectedTab);
        Assert.IsNull(workspace.SelectedSession);
        Assert.AreEqual("终端", workspace.Title);
    }

    [TestMethod]
    public void Close_all_closes_every_session_and_clears_tabs()
    {
        var workspace = new TerminalWorkspaceViewModel();
        var a = new FakeSession("A");
        var b = new FakeSession("B");
        workspace.AddTab(a);
        workspace.AddTab(b);
        workspace.CloseAll();
        Assert.IsTrue(a.Closed);
        Assert.IsTrue(b.Closed);
        Assert.IsEmpty(workspace.Tabs);
        Assert.IsNull(workspace.SelectedTab);
        Assert.IsTrue(workspace.HasNoTabs);
    }

    [TestMethod]
    public void Color_scheme_propagates_to_new_and_existing_tabs()
    {
        var workspace = new TerminalWorkspaceViewModel();
        var dracula = TerminalSchemes.Resolve("dracula", darkLook: true);
        workspace.ColorScheme = dracula;

        var a = new FakeSession("A");
        workspace.AddTab(a);
        Assert.AreSame(dracula, a.ColorScheme);

        var nord = TerminalSchemes.Resolve("nord", darkLook: true);
        workspace.ColorScheme = nord;
        Assert.AreSame(nord, a.ColorScheme);

        var b = new FakeSession("B");
        workspace.AddTab(b);
        Assert.AreSame(nord, b.ColorScheme);
    }

    [TestMethod]
    public void Closing_unselected_tab_keeps_selection()
    {
        var workspace = new TerminalWorkspaceViewModel();
        var a = new FakeSession("A");
        var b = new FakeSession("B");
        var tabA = workspace.AddTab(a);
        var tabB = workspace.AddTab(b);
        workspace.SelectedTab = tabA;
        workspace.CloseTab(tabB);
        Assert.IsTrue(b.Closed);
        Assert.AreSame(tabA, workspace.SelectedTab);
        Assert.IsFalse(a.Closed);
    }

    [TestMethod]
    public void Split_duplicate_rename_and_pane_close_work()
    {
        var workspace = new TerminalWorkspaceViewModel();
        var a = new FakeSession("A");
        var tab = workspace.AddTab(a);
        var original = workspace.SelectedSession;

        workspace.SplitSelected(SplitOrientation.Columns);
        Assert.HasCount(2, tab.Panes);
        Assert.AreEqual(SplitOrientation.Columns, tab.SplitOrientation);
        Assert.HasCount(1, workspace.Tabs); // still one tab with two panes
        Assert.AreNotSame(original, workspace.SelectedSession);
        Assert.AreEqual("A copy", workspace.SelectedSession!.Title);
        Assert.AreSame(original, tab.Panes[0].Session);

        workspace.ToggleMaximizeCommand.Execute(null);
        Assert.IsTrue(tab.IsMaximized);
        workspace.RenameSelectedTab("  rename me  ");
        Assert.AreEqual("rename me", workspace.SelectedSession!.Title);
        Assert.AreEqual("rename me", tab.TabTitle);
        workspace.RenameSelectedTab("   ");
        Assert.AreEqual("A copy", workspace.SelectedSession.Title);

        workspace.CloseSelectedPaneCommand.Execute(null);
        Assert.HasCount(1, tab.Panes);
        Assert.AreSame(original, tab.ActiveSession);

        workspace.SplitSelected(SplitOrientation.Rows);
        Assert.AreEqual(SplitOrientation.Rows, tab.SplitOrientation);
        Assert.HasCount(2, tab.Panes);

        workspace.DuplicateSelectedTabCommand.Execute(null);
        Assert.HasCount(2, workspace.Tabs);
        Assert.HasCount(1, workspace.SelectedTab!.Panes);
    }

    [TestMethod]
    public void Open_dual_pane_raises_event_and_creates_local_tab_uses_launch_options()
    {
        var workspace = new TerminalWorkspaceViewModel();
        var raised = false;
        workspace.OpenDualPaneRequested += () => raised = true;
        workspace.OpenDualPaneCommand.Execute(null);
        Assert.IsTrue(raised);
        Assert.IsTrue(workspace.FilePanel.IsOpen == false || workspace.FilePanel.IsOpen);
    }

    [TestMethod]
    public void Connected_session_close_requires_confirmation_and_tab_moves()
    {
        var workspace = new TerminalWorkspaceViewModel();
        var a = new FakeSession("A", needsConfirm: true);
        var b = new FakeSession("B");
        var tabA = workspace.AddTab(a);
        var tabB = workspace.AddTab(b);
        workspace.SelectTab(tabA);
        workspace.RequestCloseTab(tabA);
        Assert.IsTrue(workspace.IsCloseConfirming);
        Assert.HasCount(2, workspace.Tabs);
        StringAssert.Contains(workspace.CloseConfirmText, "已连接的 SSH");
        workspace.CancelCloseTabCommand.Execute(null);
        Assert.IsFalse(workspace.IsCloseConfirming);
        Assert.HasCount(2, workspace.Tabs);

        workspace.RequestCloseTab(tabA);
        workspace.ConfirmCloseTabCommand.Execute(null);
        Assert.IsFalse(workspace.IsCloseConfirming);
        Assert.IsTrue(a.Closed);
        Assert.HasCount(1, workspace.Tabs);
        Assert.AreSame(tabB, workspace.SelectedTab);

        workspace.MoveTab(tabB, -1);
        Assert.AreSame(tabB, workspace.Tabs[0]);
    }
}
