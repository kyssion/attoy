using Attoy.App.Services;
using Attoy.App.ViewModels;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace Attoy.App.Views;

public partial class TransferCenterWindow : Window
{
    public TransferCenterWindow()
    {
        InitializeComponent();
        Closed += (_, _) =>
        {
            if (DataContext is IDisposable disposable) disposable.Dispose();
        };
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
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "导出传输历史",
            SuggestedFileName = $"attoy-transfer-history-{DateTime.Now:yyyyMMdd-HHmmss}.csv",
            DefaultExtension = "csv",
            FileTypeChoices =
            [
                new FilePickerFileType("CSV 表格") { Patterns = ["*.csv"] },
                new FilePickerFileType("JSON 数据") { Patterns = ["*.json"] },
            ],
        });
        var path = file?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(path)) await vm.ExportVisibleHistoryAsync(path);
    }
}
