using Attoy.App.Services;
using Attoy.App.ViewModels;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace Attoy.App.Views;

public partial class TransferCenterView : UserControl
{
    public TransferCenterView()
    {
        InitializeComponent();
    }

    private TransferCenterViewModel? ViewModel => DataContext as TransferCenterViewModel;

    private void OnPauseTransfer(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: TransferItem item }) ViewModel?.Pause(item);
    }

    private void OnResumeTransfer(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: TransferItem item }) ViewModel?.Resume(item);
    }

    private void OnCancelTransfer(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: TransferItem item }) ViewModel?.Cancel(item);
    }

    private void OnRetryTransfer(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: TransferItem item }) ViewModel?.Retry(item);
    }

    private void OnLocateHistory(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: TransferHistoryEntry entry }) ViewModel?.LocateHistory(entry);
    }

    private void OnRetryHistory(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: TransferHistoryEntry entry }) ViewModel?.RetryHistory(entry);
    }

    private void OnRemoveHistory(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: TransferHistoryEntry entry }) ViewModel?.RemoveHistory(entry);
    }

    private async void OnExportHistory(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm) return;
        var path = await Attoy.App.Services.AppFileDialogService.PickSaveFileAsync(TopLevel.GetTopLevel(this),
            Localization.TCurrent("i18n.view.transfer_history_export"), $"attoy-transfer-history-{DateTime.Now:yyyyMMdd-HHmmss}.csv", "csv",
            [Attoy.App.Services.AppFileDialogService.FileType(Localization.TCurrent("i18n.view.transfer_history_file_type_csv"), "*.csv"),
             Attoy.App.Services.AppFileDialogService.FileType(Localization.TCurrent("i18n.view.transfer_history_file_type_json"), "*.json")]);
        if (!string.IsNullOrWhiteSpace(path)) await vm.ExportVisibleHistoryAsync(path);
    }
}
