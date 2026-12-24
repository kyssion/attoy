using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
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
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "选择私钥文件",
            AllowMultiple = false,
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path)
            await vm.ImportFileAsync(path);
    }

    private async void OnCopyPublicKey(object? sender, RoutedEventArgs e)
    {
        if (Vm?.SelectedEntry is not { } entry) return;
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null) return;
        try { await clipboard.SetTextAsync(entry.PublicKey); } catch (Exception) { }
        Vm.StatusMessage = "已复制公钥。";
    }

    private async void OnExportPrivateKey(object? sender, RoutedEventArgs e)
    {
        if (Vm?.SelectedEntry is not { } entry || Vm.GetPrivateKey(entry) is not { } privateKey ||
            TopLevel.GetTopLevel(this) is not { } top) return;
        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "导出私钥",
            SuggestedFileName = entry.Name + ".key",
        });
        if (file?.TryGetLocalPath() is not { } path) return;
        try
        {
            await File.WriteAllTextAsync(path, privateKey);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            Vm.StatusMessage = "已导出私钥（仅保存在本机所选路径）。";
        }
        catch (Exception ex)
        {
            Vm.ErrorMessage = "导出私钥失败：" + ex.Message;
        }
    }

    private async void OnRename(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { SelectedEntry: { } selected } vm || TopLevel.GetTopLevel(this) is not Window owner) return;
        var dialog = new TextInputDialog("重命名密钥", selected.Name);
        var name = await dialog.ShowDialog<string?>(owner);
        if (!string.IsNullOrWhiteSpace(name)) vm.RenameSelected(name);
    }

    private async void OnImportCertificate(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { SelectedEntry: not null } vm || TopLevel.GetTopLevel(this) is not { } top) return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "选择 OpenSSH 用户证书（*-cert.pub）",
            AllowMultiple = false,
        });
        if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path) return;
        try { vm.SetCertificateForSelected(await File.ReadAllTextAsync(path)); }
        catch (Exception ex) { vm.ErrorMessage = "读取证书失败：" + ex.Message; }
    }

    private void OnClearCertificate(object? sender, RoutedEventArgs e) => Vm?.ClearCertificateForSelected();

    private void OnDeploy(object? sender, RoutedEventArgs e) => Vm?.RequestDeploySelected();

}
