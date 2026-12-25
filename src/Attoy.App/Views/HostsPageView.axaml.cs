using Attoy.App.ViewModels;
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
        if (!string.IsNullOrEmpty(path)) vm.ImportFile(path);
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
