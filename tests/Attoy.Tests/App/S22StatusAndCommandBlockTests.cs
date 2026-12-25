using System.Text;
using Attoy.App.Services;
using Attoy.App.ViewModels;

namespace Attoy.Tests.App;

[TestClass]
public sealed class TabActivityStatusTests
{
    private sealed class FakeSession : TerminalSessionViewModel
    {
        public FakeSession() : base(TerminalPreferences.Default) { }
        public override string Title => "fake";
        public override string Subtitle => "fake";
        public override Task StartAsync() => Task.CompletedTask;
        public override Task SendInputAsync(byte[] data) => Task.CompletedTask;
        public override void Resize(int columns, int rows) { }
        public override void Close() { StopRecording(); StopOutputLogging(); }
        public void Feed(string text) => FeedAndRedraw(Encoding.UTF8.GetBytes(text));
    }

    [TestMethod]
    public void Inactive_tab_marks_output_finish_and_failure_and_clears_on_select()
    {
        var workspace = new TerminalWorkspaceViewModel();
        var s1 = new FakeSession();
        var s2 = new FakeSession();
        var tab1 = workspace.AddTab(s1);
        workspace.AddTab(s2);
        Assert.IsFalse(tab1.IsActiveTab);
        Assert.IsFalse(tab1.IsOutputBadgeVisible);

        s1.Feed("background output");
        Assert.IsTrue(tab1.HasOutputActivity);
        Assert.IsTrue(tab1.IsOutputBadgeVisible);
        Assert.AreEqual("#2563EB", tab1.OutputBadgeColor);

        s1.Feed("\u001b]133;C\a ok\r\n\u001b]133;D;0\a");
        Assert.IsTrue(tab1.HasFinishedActivity);
        Assert.IsFalse(tab1.HasFailedActivity);
        Assert.AreEqual("#16A34A", tab1.OutputBadgeColor);

        s1.Feed("\u001b]133;C\a bad\r\n\u001b]133;D;1\a");
        Assert.IsTrue(tab1.HasFailedActivity);
        Assert.AreEqual("#DC2626", tab1.OutputBadgeColor);

        workspace.SelectTab(tab1);
        Assert.IsTrue(tab1.IsActiveTab);
        Assert.IsFalse(tab1.HasOutputActivity);
        Assert.IsFalse(tab1.HasFinishedActivity);
        Assert.IsFalse(tab1.HasFailedActivity);
        Assert.IsFalse(tab1.IsOutputBadgeVisible);

        s1.Feed("active output");
        Assert.IsFalse(tab1.HasOutputActivity);
    }

    [TestMethod]
    public void Command_block_panel_state_and_clear()
    {
        var session = new FakeSession();
        Assert.IsFalse(session.HasCommandBlocks);
        session.Feed("\u001b]133;C\a hello\r\n\u001b]133;D;0\a");
        Assert.IsTrue(session.HasCommandBlocks);
        Assert.IsNotNull(session.SelectedCommandBlock);
        session.IsCommandBlockPanelOpen = true;
        Assert.IsTrue(session.IsCommandBlockPanelOpen);
        Assert.AreEqual("成功", session.SelectedCommandBlock!.ExitLabel);
        Assert.IsNotEmpty(session.SelectedCommandBlock.Header);
        session.ClearCommandBlocks();
        Assert.IsFalse(session.HasCommandBlocks);
        Assert.IsNull(session.SelectedCommandBlock);
    }
}
