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
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "导入快捷命令（Motty JSON / Netcatty / 裸 JSON / Xshell / 纯文本）",
            AllowMultiple = false,
        });
        var path = files.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrEmpty(path)) vm.ImportFile(path);
    }

    private async void OnExportJsonClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SnippetsPageViewModel vm) return;
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "导出快捷命令 JSON",
            SuggestedFileName = "attoy-snippets.json",
            DefaultExtension = "json",
        });
        var path = file?.TryGetLocalPath();
        if (!string.IsNullOrEmpty(path)) vm.ExportJson(path);
    }

    private async void OnExportTextClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SnippetsPageViewModel vm) return;
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "导出快捷命令纯文本",
            SuggestedFileName = "attoy-snippets.txt",
            DefaultExtension = "txt",
        });
        var path = file?.TryGetLocalPath();
        if (!string.IsNullOrEmpty(path)) vm.ExportPlainText(path);
    }
}
