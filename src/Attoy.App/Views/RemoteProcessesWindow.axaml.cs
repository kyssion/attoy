using Attoy.App.Services;
using Attoy.App.ViewModels;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Input.Platform;

namespace Attoy.App.Views;

public partial class RemoteProcessesWindow : Window
{
    public RemoteProcessesWindow()
    {
        InitializeComponent();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
        };
    }

    private void OnCopyPidClick(object? sender, RoutedEventArgs e) =>
        CopySelected(process => process.PidText, Localization.TCurrent("i18n.view.remote_process_copied_pid"));

    private void OnCopyUserClick(object? sender, RoutedEventArgs e) =>
        CopySelected(process => process.User, Localization.TCurrent("i18n.view.remote_process_copied_user"));

    private void OnCopyCommandClick(object? sender, RoutedEventArgs e) =>
        CopySelected(process => process.Command, Localization.TCurrent("i18n.view.remote_process_copied_command"));

    private void CopySelected(Func<RemoteProcessItem, string> selector, string label)
    {
        if (DataContext is not RemoteProcessesViewModel vm || vm.SelectedProcess is not { } item) return;
        var text = selector(item);
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null) return;
        _ = CopyAsync(clipboard, text, vm, label);
    }

    private static async Task CopyAsync(IClipboard clipboard, string text, RemoteProcessesViewModel vm, string label)
    {
        try
        {
            await clipboard.SetTextAsync(text);
            vm.ReportStatus(Localization.FormatCurrent("i18n.view.remote_process_copied_status_format", label, Shorten(text, 80)));
        }
        catch (Exception ex)
        {
            vm.ReportError(Localization.FormatCurrent("i18n.view.remote_process_copy_failed_format", ex.Message));
        }
    }

    private static string Shorten(string text, int max)
    {
        var single = text.Replace('\n', ' ').Replace('\r', ' ');
        return single.Length <= max ? single : single[..max] + "…";
    }
}
