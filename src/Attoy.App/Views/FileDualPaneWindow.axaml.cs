using Avalonia.Controls;
using Avalonia.Interactivity;
using Attoy.App.ViewModels;

namespace Attoy.App.Views;

public partial class FileDualPaneWindow : Window
{
    public FileDualPaneWindow()
    {
        InitializeComponent();
    }

    private void OnPauseTransfer(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: TransferItem item } && DataContext is FilePanelViewModel panel)
            panel.PauseTransfer(item);
    }

    private void OnResumeTransfer(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: TransferItem item } && DataContext is FilePanelViewModel panel)
            panel.ResumeTransfer(item);
    }

    private void OnCancelTransfer(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: TransferItem item } && DataContext is FilePanelViewModel panel)
            panel.CancelTransfer(item);
    }

    private void OnRetryTransfer(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: TransferItem item } && DataContext is FilePanelViewModel panel)
            panel.RetryTransfer(item);
    }
}
