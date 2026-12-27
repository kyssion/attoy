using Attoy.App.ViewModels;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace Attoy.App.Views;

public partial class SessionLogsPageView : UserControl
{
    public SessionLogsPageView()
    {
        InitializeComponent();
    }

    private async void OnExportJsonClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SessionLogsPageViewModel vm) return;
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "导出会话日志（JSON）",
            SuggestedFileName = $"attoy-session-logs-{DateTime.Now:yyyyMMdd-HHmmss}.json",
            DefaultExtension = "json",
        });
        var path = file?.TryGetLocalPath();
        if (!string.IsNullOrEmpty(path)) vm.ExportJson(path);
    }

    private async void OnExportCsvClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SessionLogsPageViewModel vm) return;
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "导出会话日志（CSV）",
            SuggestedFileName = $"attoy-session-logs-{DateTime.Now:yyyyMMdd-HHmmss}.csv",
            DefaultExtension = "csv",
        });
        var path = file?.TryGetLocalPath();
        if (!string.IsNullOrEmpty(path)) vm.ExportCsv(path);
    }
}
