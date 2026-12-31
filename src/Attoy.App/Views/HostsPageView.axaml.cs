using Attoy.App.ViewModels;
using Attoy.Import;
using Attoy.App.Services;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace Attoy.App.Views;

public partial class HostsPageView : UserControl
{
    public HostsPageView()
    {
        InitializeComponent();
    }

    private async void OnImportClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not HostsPageViewModel vm) return;
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        var path = await AppFileDialogService.PickOpenFileAsync(top,
            Localization.TCurrent("i18n.view.hosts_import_dialog_title"));
        if (string.IsNullOrEmpty(path)) return;
        var importerId = string.IsNullOrEmpty(vm.SelectedImporterOption?.Id) ? HostsPageViewModel.DetectImporter(path) : vm.SelectedImporterOption.Id;
        string? masterPassword = null;
        if (vm.ImporterRequiresPassword(importerId, path))
        {
            if (top is not Window owner) return;
            var importerName = HostImportService.BuiltIn.FirstOrDefault(i => i.Id.Equals(importerId, StringComparison.OrdinalIgnoreCase))?.DisplayName ?? Localization.TCurrent("i18n.view.hosts_importer_fallback");
            var dialog = new TextInputDialog(Localization.FormatCurrent("i18n.view.hosts_import_master_password_prompt_format", importerName), string.Empty);
            masterPassword = await dialog.ShowDialog<string?>(owner);
            if (masterPassword is null) return;
        }
        var (plaintextCount, previewError) = vm.PreviewPlaintextPasswords(importerId, path, masterPassword);
        if (!string.IsNullOrEmpty(previewError))
        {
            vm.ReportImportFailure(previewError);
            return;
        }
        var confirmPlaintext = false;
        if (plaintextCount > 0 && top is Window confirmOwner)
        {
            var canPersist = vm.CanPersistImportedCredentials;
            var confirm = new ConfirmDialog(Localization.TCurrent("i18n.view.hosts_import_password_confirm_title"),
                canPersist
                    ? Localization.FormatCurrent("i18n.view.hosts_import_password_confirm_vault_message_format", plaintextCount)
                    : Localization.FormatCurrent("i18n.view.hosts_import_password_confirm_no_vault_message_format", plaintextCount),
                canPersist ? Localization.TCurrent("i18n.view.hosts_import_and_save_to_vault") : Localization.TCurrent("i18n.view.hosts_import_hosts_only"),
                Localization.TCurrent("i18n.view.common_cancel"));
            var proceed = await confirm.ShowDialog<bool>(confirmOwner);
            if (!proceed) return;
            confirmPlaintext = canPersist;
        }
        vm.ImportWithOptions(importerId, path, masterPassword, confirmPlaintext);
    }

    private async void OnExportExcelClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not HostsPageViewModel vm) return;
        var path = await AppFileDialogService.PickSaveFileAsync(TopLevel.GetTopLevel(this), Localization.TCurrent("i18n.view.hosts_export_excel"),
            "attoy-hosts.xlsx", "xlsx");
        if (!string.IsNullOrEmpty(path)) vm.ExportExcel(path);
    }

    private async void OnSyncSshConfigClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not HostsPageViewModel vm) return;
        var defaultPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh", "config");
        if (File.Exists(defaultPath))
        {
            vm.SyncSshConfig(defaultPath);
            return;
        }
        var path = await AppFileDialogService.PickOpenFileAsync(TopLevel.GetTopLevel(this), Localization.TCurrent("i18n.view.hosts_select_ssh_config_to_sync"));
        if (!string.IsNullOrEmpty(path)) vm.SyncSshConfig(path);
    }
}
