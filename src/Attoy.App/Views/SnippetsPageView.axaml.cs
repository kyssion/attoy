using Attoy.App.Services;
using Attoy.App.ViewModels;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace Attoy.App.Views;

public partial class SnippetsPageView : UserControl
{
    public SnippetsPageView()
    {
        InitializeComponent();
    }

    private async void OnImportClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SnippetsPageViewModel vm) return;
        var path = await AppFileDialogService.PickOpenFileAsync(TopLevel.GetTopLevel(this),
            Localization.TCurrent("i18n.view.snippets_import_dialog_title"));
        if (!string.IsNullOrEmpty(path)) vm.ImportFile(path);
    }

    private async void OnExportJsonClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SnippetsPageViewModel vm) return;
        var path = await AppFileDialogService.PickSaveFileAsync(TopLevel.GetTopLevel(this), Localization.TCurrent("i18n.view.snippets_export_json"),
            "attoy-snippets.json", "json");
        if (!string.IsNullOrEmpty(path)) vm.ExportJson(path);
    }

    private async void OnExportTextClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SnippetsPageViewModel vm) return;
        var path = await AppFileDialogService.PickSaveFileAsync(TopLevel.GetTopLevel(this), Localization.TCurrent("i18n.view.snippets_export_text"),
            "attoy-snippets.txt", "txt");
        if (!string.IsNullOrEmpty(path)) vm.ExportPlainText(path);
    }
}
