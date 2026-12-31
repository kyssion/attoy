using Attoy.App.Services;
using Attoy.App.ViewModels;
using Avalonia.Controls;

namespace Attoy.App.Views;

public partial class FileDualPaneWindow : Window
{
    public FileDualPaneWindow()
    {
        InitializeComponent();
        Closing += async (_, e) =>
        {
            if (e.Cancel || DataContext is not FileDualPaneViewModel { TransferQueue.ActiveCount: > 0 } vm) return;
            e.Cancel = true;
            var confirm = new ConfirmDialog(
                Localization.TCurrent("i18n.view.file_dual_pane_close_title"),
                Localization.FormatCurrent("i18n.view.file_dual_pane_active_transfers_message_format", vm.TransferQueue.ActiveCount),
                Localization.TCurrent("i18n.view.file_dual_pane_close_and_cancel"),
                Localization.TCurrent("i18n.view.file_dual_pane_continue_transfers"));
            if (await confirm.ShowDialog<bool>(this))
            {
                vm.TransferQueue.CancelAll();
                Close();
            }
        };
    }
}
