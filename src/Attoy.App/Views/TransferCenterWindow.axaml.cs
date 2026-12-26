using Attoy.App.Services;
using Attoy.App.ViewModels;
using Avalonia.Controls;
using Avalonia.Interactivity;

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
}
