using Attoy.App.ViewModels;
using Attoy.Terminal;

namespace Attoy.Tests.App;

[TestClass]
public sealed class TerminalWorkspaceTests
{
    private sealed class FakeSession : TerminalSessionViewModel
    {
        public FakeSession(string title) => Title = title;
        public override string Title { get; }
        public override string Subtitle => "fake";
        public bool Closed { get; private set; }
        public override Task StartAsync() => Task.CompletedTask;
        public override Task SendInputAsync(byte[] data) => Task.CompletedTask;
        public override void Resize(int columns, int rows) { }
        public override void Close() => Closed = true;
    }

    [TestMethod]
    public void Add_select_and_close_tabs_keeps_a_neighbour_selected()
    {
        var workspace = new TerminalWorkspaceViewModel();
        Assert.IsTrue(workspace.HasNoTabs);
        var a = new FakeSession("A");
        var b = new FakeSession("B");
        var c = new FakeSession("C");
        workspace.AddTab(a);
        workspace.AddTab(b);
        workspace.AddTab(c);
        Assert.IsFalse(workspace.HasNoTabs);
        Assert.AreSame(c, workspace.SelectedTab);

        workspace.SelectedTab = b;
        workspace.CloseTab(b);
        Assert.IsTrue(b.Closed);
        Assert.HasCount(2, workspace.Tabs);
        Assert.AreSame(c, workspace.SelectedTab);

        workspace.CloseTab(c);
        Assert.IsTrue(c.Closed);
        Assert.AreSame(a, workspace.SelectedTab);

        workspace.CloseTab(a);
        Assert.IsTrue(a.Closed);
        Assert.IsTrue(workspace.HasNoTabs);
        Assert.IsNull(workspace.SelectedTab);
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
        workspace.AddTab(a);
        workspace.AddTab(b);
        workspace.SelectedTab = a;
        workspace.CloseTab(b);
        Assert.IsTrue(b.Closed);
        Assert.AreSame(a, workspace.SelectedTab);
        Assert.IsFalse(a.Closed);
    }
}
