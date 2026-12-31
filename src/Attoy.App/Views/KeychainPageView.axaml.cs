using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Attoy.App.Services;
using Attoy.App.ViewModels;

namespace Attoy.App.Views;

public partial class KeychainPageView : UserControl
{
    public KeychainPageView()
    {
        InitializeComponent();
    }

    private KeychainPageViewModel? Vm => DataContext as KeychainPageViewModel;

    private async void OnImportFile(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm || TopLevel.GetTopLevel(this) is not { } top) return;
        var path = await AppFileDialogService.PickOpenFileAsync(top, Localization.TCurrent("i18n.view.keychain_select_private_key_file"));
        if (!string.IsNullOrEmpty(path))
            await vm.ImportFileAsync(path);
    }

    private async void OnCopyPublicKey(object? sender, RoutedEventArgs e)
    {
        if (Vm?.SelectedEntry is not { } entry) return;
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null) return;
        try { await clipboard.SetTextAsync(entry.PublicKey); } catch (Exception) { }
        Vm.StatusMessage = Localization.TCurrent("i18n.view.keychain_public_key_copied");
    }

    private async void OnExportPrivateKey(object? sender, RoutedEventArgs e)
    {
        if (Vm?.SelectedEntry is not { } entry || Vm.GetPrivateKey(entry) is not { } privateKey ||
            TopLevel.GetTopLevel(this) is not { } top) return;
        var path = await AppFileDialogService.PickSaveFileAsync(top, Localization.TCurrent("i18n.view.keychain_export_private_key"), entry.Name + ".key");
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            await File.WriteAllTextAsync(path, privateKey);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            Vm.StatusMessage = Localization.TCurrent("i18n.view.keychain_private_key_exported");
        }
        catch (Exception ex)
        {
            Vm.ErrorMessage = Localization.FormatCurrent("i18n.view.keychain_export_private_key_failed_format", ex.Message);
        }
    }

    private async void OnRename(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { SelectedEntry: { } selected } vm || TopLevel.GetTopLevel(this) is not Window owner) return;
        var dialog = new TextInputDialog(Localization.TCurrent("i18n.view.keychain_rename_key"), selected.Name);
        var name = await dialog.ShowDialog<string?>(owner);
        if (!string.IsNullOrWhiteSpace(name)) vm.RenameSelected(name);
    }

    private async void OnImportCertificate(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { SelectedEntry: not null } vm || TopLevel.GetTopLevel(this) is not { } top) return;
        var path = await AppFileDialogService.PickOpenFileAsync(top, Localization.TCurrent("i18n.view.keychain_select_user_certificate"));
        if (string.IsNullOrEmpty(path)) return;
        try { vm.SetCertificateForSelected(await File.ReadAllTextAsync(path)); }
        catch (Exception ex) { vm.ErrorMessage = Localization.FormatCurrent("i18n.view.keychain_read_certificate_failed_format", ex.Message); }
    }

    private void OnClearCertificate(object? sender, RoutedEventArgs e) => Vm?.ClearCertificateForSelected();

    private void OnDeploy(object? sender, RoutedEventArgs e) => Vm?.RequestDeploySelected();

}
