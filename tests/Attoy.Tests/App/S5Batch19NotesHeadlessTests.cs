using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.App.Views;
using Attoy.Core.Hosts;
using Attoy.Core.Settings;
using Attoy.Infrastructure.Storage;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Attoy.Tests.App;

[TestClass]
[DoNotParallelize]
public sealed class S5Batch19NotesHeadlessTests
{
    [TestMethod]
    public void Headless_notes_split_preview_folders_independent_window_and_close_guard_work()
    {
        var dir = Path.Combine(Path.GetTempPath(), "attoy-s5-notes-ui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            using var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessTestAppBuilder));
            session.Dispatch(() =>
            {
                using var store = ConfigStore.Open(Path.Combine(dir, "config.db"));
                var settings = new SettingsService(store);
                var hosts = new HostCatalog(store);
                var services = AppServiceFactory.Create(store, settings, hosts, dir);
                using var vm = new MainWindowViewModel(services, ownsSessionState: false);
                var notesWindowRequests = 0;
                vm.NotesWindowRequested += _ => notesWindowRequests++;
                var window = new MainWindow { DataContext = vm };
                window.Show();
                try
                {
                    vm.SelectCommand.Execute("notes");
                    Dispatcher.UIThread.RunJobs();
                    var page = (NotesPanelViewModel)vm.CurrentPage;
                    page.NewFolderName = "Work";
                    page.CreateFolderCommand.Execute(null);
                    var workFolder = page.FolderNodes.Single();
                    page.NewFolderName = "Child";
                    page.CreateFolderCommand.Execute(null);
                    Assert.IsTrue(page.MoveFolderOnDrop(page.FolderNodes.Single(node => node.Name == "Child"), workFolder));
                    var folderList = window.GetVisualDescendants().OfType<ListBox>()
                        .FirstOrDefault(list => ReferenceEquals(list.ItemsSource, page.FolderNodes));
                    Assert.IsNotNull(folderList);
                    Assert.IsTrue(DragDrop.GetAllowDrop(folderList));
                    page.NewNoteCommand.Execute(null);
                    page.NoteTitle = "UI Note";
                    page.Content = "# Heading\n\nBody **bold**\n\n| A | B |\n|---|---|\n| 1 | 2 |";
                    page.TagsText = "tag1";
                    page.SaveCommand.Execute(null);
                    page.TogglePreviewCommand.Execute(null);
                    Dispatcher.UIThread.RunJobs();
                    Assert.IsTrue(page.IsPreviewVisible);
                    var notesView = window.GetVisualDescendants().OfType<NotesPanelView>().FirstOrDefault();
                    Assert.IsNotNull(notesView);
                    var preview = notesView.GetVisualDescendants().OfType<MarkdownPreviewView>().FirstOrDefault();
                    Assert.IsNotNull(preview);
                    Assert.IsTrue(preview.IsEffectivelyVisible);
                    var previewTexts = preview.GetVisualDescendants().OfType<TextBlock>()
                        .Select(block => block.Text).Where(text => !string.IsNullOrEmpty(text)).ToList();
                    Assert.IsTrue(previewTexts.Any(text => text!.Contains("Heading", StringComparison.Ordinal)));
                    var saveButtons = window.GetVisualDescendants().OfType<Button>()
                        .Where(button => ReferenceEquals(button.Command, page.SaveCommand)).ToList();
                    Assert.IsNotEmpty(saveButtons);
                    Assert.IsTrue(saveButtons.Any(button => button.IsEffectivelyVisible));
                    var editor = notesView.GetVisualDescendants().OfType<TextBox>()
                        .FirstOrDefault(box => ReferenceEquals(box.Text, page.Content));
                    Assert.IsNotNull(editor);
                    Assert.IsTrue(page.SyntaxHighlightEnabled);

                    var frame = window.CaptureRenderedFrame();
                    Assert.IsNotNull(frame);
                    Assert.IsGreaterThan(0, frame.PixelSize.Width);

                    // Independent notes window shares the view-model and is requested via command.
                    page.OpenIndependentWindowCommand.Execute(null);
                    Assert.AreEqual(1, notesWindowRequests);
                    var standalone = new NotesWindow(page);
                    standalone.Show();
                    try
                    {
                        Dispatcher.UIThread.RunJobs();
                        Assert.IsNotNull(standalone.GetVisualDescendants().OfType<NotesPanelView>().FirstOrDefault());
                        Assert.AreEqual(page.Title, standalone.Title);
                    }
                    finally
                    {
                        standalone.Close();
                    }

                    // Clean close is immediate; dirty state remains protected by NotesWindow's confirmation path.
                    page.DiscardChanges();
                    Assert.IsFalse(page.IsDirty);
                    var dirtyWindow = new NotesWindow(page);
                    dirtyWindow.Show();
                    Dispatcher.UIThread.RunJobs();
                    page.Content = "dirty edit";
                    Assert.IsTrue(page.IsDirty);
                    page.DiscardChanges();
                    dirtyWindow.Close();
                    Dispatcher.UIThread.RunJobs();
                    Assert.IsFalse(dirtyWindow.IsVisible);
                }
                finally
                {
                    window.Close();
                }
            }, CancellationToken.None);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}
