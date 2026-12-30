using Attoy.App.ViewModels;
using Attoy.Import;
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
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "导入主机（OpenSSH / PuTTY / Xshell / MobaXterm / WinSCP / WindTerm / Electerm / Tabby）",
            AllowMultiple = false,
        });
        var path = files.FirstOrDefault()?.TryGetLocalPath();
        if (string.IsNullOrEmpty(path)) return;
        var importerId = string.IsNullOrEmpty(vm.SelectedImporterOption?.Id) ? HostsPageViewModel.DetectImporter(path) : vm.SelectedImporterOption.Id;
        string? masterPassword = null;
        if (vm.ImporterRequiresPassword(importerId, path))
        {
            if (top is not Window owner) return;
            var importerName = HostImportService.BuiltIn.FirstOrDefault(i => i.Id.Equals(importerId, StringComparison.OrdinalIgnoreCase))?.DisplayName ?? "导入器";
            var dialog = new TextInputDialog($"输入 {importerName} 主密码/导出密码以解锁保存的登录信息（仅用于本次导入，不保存）", string.Empty);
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
            var confirm = new ConfirmDialog("导入密码确认",
                canPersist
                    ? $"检测到 {plaintextCount} 个保存的登录密码。确认后将只把密码写入已解锁的加密保险库，主机记录仅保存凭据引用；不会写入设置或明文文件。"
                    : $"检测到 {plaintextCount} 个保存的登录密码，但保险库尚未解锁，无法安全保存。继续将只导入主机并丢弃这些密码。",
                canPersist ? "导入并存入保险库" : "仅导入主机（不保存密码）",
                "取消");
            var proceed = await confirm.ShowDialog<bool>(confirmOwner);
            if (!proceed) return;
            confirmPlaintext = canPersist;
        }
        vm.ImportWithOptions(importerId, path, masterPassword, confirmPlaintext);
    }

    private async void OnExportExcelClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not HostsPageViewModel vm) return;
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "导出主机目录 Excel",
            SuggestedFileName = "attoy-hosts.xlsx",
            DefaultExtension = "xlsx",
        });
        var path = file?.TryGetLocalPath();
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
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "选择要同步的 SSH config",
            AllowMultiple = false,
        });
        var path = files.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrEmpty(path)) vm.SyncSshConfig(path);
    }
}
