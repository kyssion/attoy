using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Interactivity;
using Attoy.App.ViewModels;

namespace Attoy.App.Views;

public partial class SettingsPageView : UserControl
{
    public SettingsPageView()
    {
        InitializeComponent();
    }

    private void OnResetCurrentCategory(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsPageViewModel vm) vm.ResetCurrentCategory();
    }

    private async void OnImportHighlightsClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsPageViewModel vm) return;
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "导入高亮规则", AllowMultiple = false });
        var path = files.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrEmpty(path)) vm.ImportHighlightRules(path);
    }

    private async void OnImportThemeClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsPageViewModel vm) return;
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "导入 .xresources 配色",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Xresources") { Patterns = ["*.xresources", "*.Xresources", "*.txt"] }],
        });
        var path = files.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrEmpty(path)) vm.ImportThemeFile(path);
    }

    private void OnOpenDataDirectoryClick(object? sender, RoutedEventArgs e) => (DataContext as SettingsPageViewModel)?.OpenDataDirectory();
    private void OnOpenLogDirectoryClick(object? sender, RoutedEventArgs e) => (DataContext as SettingsPageViewModel)?.OpenLogDirectory();

    private async void OnExportLogsClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsPageViewModel vm) return;
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "导出日志与诊断包",
            SuggestedFileName = $"attoy-logs-{DateTime.Now:yyyyMMdd-HHmmss}.zip",
            DefaultExtension = "zip",
        });
        var path = file?.TryGetLocalPath();
        if (string.IsNullOrEmpty(path)) return;
        vm.ExportLogBundle(path, $"Attoy {vm.Version}\nDataDirectory: {vm.DataDirectory}\nLogDirectory: {vm.LogDirectory}\n");
    }

    private void OnRefreshVaultEntriesClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsPageViewModel vm) vm.RefreshVaultEntries();
    }

    private async void OnPickDownloadDirectoryClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsPageViewModel vm) return;
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "选择固定下载目录",
            AllowMultiple = false,
        });
        var path = folders.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrEmpty(path)) vm.SftpDownloadDirectory = path;
    }

    private async void OnImportTriggersClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsPageViewModel vm) return;
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "导入输出触发器", AllowMultiple = false });
        var path = files.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrEmpty(path)) vm.ImportTriggerRules(path);
    }

    private async void OnExportTriggersClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsPageViewModel vm) return;
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "导出输出触发器",
            SuggestedFileName = "attoy-triggers.json",
            DefaultExtension = "json",
        });
        var path = file?.TryGetLocalPath();
        if (!string.IsNullOrEmpty(path)) vm.ExportTriggerRules(path);
    }

    private async void OnExportHighlightsClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsPageViewModel vm) return;
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "导出高亮规则",
            SuggestedFileName = "attoy-highlights.json",
            DefaultExtension = "json",
        });
        var path = file?.TryGetLocalPath();
        if (!string.IsNullOrEmpty(path)) vm.ExportHighlightRules(path);
    }

    private async void OnExportBackupClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsPageViewModel vm) return;
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "导出加密备份",
            SuggestedFileName = $"attoy-backup-{DateTime.Now:yyyyMMdd-HHmmss}.attoybak",
            DefaultExtension = "attoybak",
        });
        var path = file?.TryGetLocalPath();
        if (string.IsNullOrEmpty(path)) return;
        if (top is not Window owner) return;
        var dialog = new BackupPasswordDialog(BackupPasswordMode.Export);
        var password = await dialog.ShowDialog<string?>(owner);
        if (password is not null) vm.ExportBackup(path, password);
    }

    private async void OnImportBackupClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsPageViewModel vm) return;
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "导入加密备份",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Attoy 加密备份") { Patterns = ["*.attoybak"] }],
        });
        var path = files.FirstOrDefault()?.TryGetLocalPath();
        if (string.IsNullOrEmpty(path)) return;
        if (top is not Window owner) return;
        var dialog = new BackupPasswordDialog(BackupPasswordMode.Import);
        var password = await dialog.ShowDialog<string?>(owner);
        if (password is null) return;
        var confirm = new ConfirmDialog(
            "导入加密备份",
            "导入会覆盖同名记录并保留 config.db.before-restore 安全副本；保险库与系统密钥不包含在备份中。确定继续？",
            "导入", "取消");
        if (!await confirm.ShowDialog<bool>(owner)) return;
        vm.ImportBackup(path, password);
    }

    private async void OnImportMottyClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsPageViewModel vm) return;
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "选择 Motty 数据目录（包含 config.db）",
            AllowMultiple = false,
        });
        var path = folders.FirstOrDefault()?.TryGetLocalPath();
        if (string.IsNullOrEmpty(path)) return;
        vm.ImportMottyData(path);
    }
}
