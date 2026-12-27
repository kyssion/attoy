using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.App.Views;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;

namespace Attoy.Tests.App;

[TestClass]
public sealed class S34EditorChromeTests
{
    [TestMethod]
    public void Editor_viewport_math_computes_visible_line_range_and_line_positions()
    {
        Assert.AreEqual((1, 11), EditorViewportMath.VisibleLineRange(0, 180, 20, 18));
        Assert.AreEqual((10, 21), EditorViewportMath.VisibleLineRange(-180, 180, 50, 18));
        Assert.AreEqual((1, 5), EditorViewportMath.VisibleLineRange(0, 180, 5, 18));
        Assert.AreEqual((1, 0), EditorViewportMath.VisibleLineRange(0, 0, 10, 18));
        Assert.AreEqual((1, 0), EditorViewportMath.VisibleLineRange(0, 180, 0, 18));
        Assert.AreEqual((1, 0), EditorViewportMath.VisibleLineRange(0, 180, 10, 0));
        Assert.AreEqual(10, EditorViewportMath.LineTop(10, 1, 18));
        Assert.AreEqual(46, EditorViewportMath.LineTop(10, 3, 18));
        Assert.AreEqual(-2, EditorViewportMath.LineTop(-20, 2, 18));
    }

    [TestMethod]
    [DoNotParallelize]
    public void File_editor_view_renders_line_numbers_and_current_line_highlight_in_headless_window()
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessTestAppBuilder));
        session.Dispatch(() =>
        {
            var vm = new FileEditorViewModel(new LocalFileBackend(),
                new FileEntry("sample.cs", "/tmp/sample.cs", 0, FileEntryKind.File, "rw-r--r--", null))
            {
                Text = "line1\nline2\nline3\n",
            };
            var view = new FileEditorView { DataContext = vm };
            var window = new Window { Width = 600, Height = 400, Content = view };
            window.Show();
            try
            {
                _ = window.CaptureRenderedFrame();
                var numbers = view.GetVisualDescendants().OfType<TextBlock>()
                    .Where(block => block.IsVisible && block.Text is "1" or "2" or "3" or "4").ToList();
                Assert.IsNotEmpty(numbers);
                var highlight = view.GetVisualDescendants().OfType<Border>()
                    .FirstOrDefault(border => border.Name == "CurrentLineHighlight");
                Assert.IsNotNull(highlight);
                Assert.IsTrue(highlight.IsVisible);

                vm.WordWrap = true;
                _ = window.CaptureRenderedFrame();
                Assert.IsFalse(highlight.IsVisible);
                vm.WordWrap = false;
                _ = window.CaptureRenderedFrame();
                Assert.IsTrue(highlight.IsVisible);
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);
    }
}
