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

    private void OnRefreshVaultEntriesClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsPageViewModel vm) vm.RefreshVaultEntries();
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
}
