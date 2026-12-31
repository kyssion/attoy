using Attoy.App.Services;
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
        var path = await AppFileDialogService.PickSaveFileAsync(TopLevel.GetTopLevel(this), Localization.TCurrent("i18n.view.session_logs_export_json"),
            $"attoy-session-logs-{DateTime.Now:yyyyMMdd-HHmmss}.json", "json");
        if (!string.IsNullOrEmpty(path)) vm.ExportJson(path);
    }

    private async void OnExportCsvClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SessionLogsPageViewModel vm) return;
        var path = await AppFileDialogService.PickSaveFileAsync(TopLevel.GetTopLevel(this), Localization.TCurrent("i18n.view.session_logs_export_csv"),
            $"attoy-session-logs-{DateTime.Now:yyyyMMdd-HHmmss}.csv", "csv");
        if (!string.IsNullOrEmpty(path)) vm.ExportCsv(path);
    }
}
