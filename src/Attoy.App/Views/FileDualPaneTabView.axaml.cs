using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Attoy.App.ViewModels;

namespace Attoy.App.Views;

public partial class FileDualPaneTabView : UserControl
{
    public FileDualPaneTabView()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.F5 || DataContext is not FilePanelViewModel panel) return;
        var remoteSelected = panel.RemoteBrowser?.GetSelectedEntries().Count ?? 0;
        var localSelected = panel.LocalBrowser.GetSelectedEntries().Count;
        if (remoteSelected > 0 && localSelected == 0)
            _ = panel.DownloadSelectedAsync();
        else
            _ = panel.UploadSelectedAsync();
        e.Handled = true;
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
