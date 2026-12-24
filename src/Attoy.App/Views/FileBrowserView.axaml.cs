using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Attoy.App.ViewModels;

namespace Attoy.App.Views;

public partial class FileBrowserView : UserControl
{
    public FileBrowserView()
    {
        InitializeComponent();
    }

    private FileBrowserViewModel? Browser => DataContext as FileBrowserViewModel;

    private async void OnPathKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Browser is not { } vm) return;
        e.Handled = true;
        await vm.NavigateAsync(vm.PathInput);
    }

    private async void OnEntryDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (Browser is not { SelectedEntry: { IsDirectory: true } entry } vm) return;
        await vm.NavigateAsync(entry.Entry.FullPath);
    }

    private async void OnNewFolder(object? sender, RoutedEventArgs e)
    {
        if (Browser is not { } vm || TopLevel.GetTopLevel(this) is not Window owner) return;
        var dialog = new TextInputDialog("新建目录名称", string.Empty);
        var name = await dialog.ShowDialog<string?>(owner);
        if (!string.IsNullOrWhiteSpace(name)) await vm.CreateDirectoryAsync(name);
    }

    private async void OnRename(object? sender, RoutedEventArgs e)
    {
        if (Browser is not { SelectedEntry: { } selected } vm || TopLevel.GetTopLevel(this) is not Window owner)
        {
            if (Browser is { } b) b.StatusMessage = "请先选择要重命名的条目。";
            return;
        }
        var dialog = new TextInputDialog("重命名为", selected.Name);
        var name = await dialog.ShowDialog<string?>(owner);
        if (!string.IsNullOrWhiteSpace(name)) await vm.RenameSelectedAsync(name);
    }

    private async void OnDelete(object? sender, RoutedEventArgs e)
    {
        if (Browser is not { SelectedEntry: { } selected } vm) return;
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var message = selected.IsDirectory
            ? $"确认删除目录「{selected.Name}」及其全部内容？"
            : $"确认删除文件「{selected.Name}」？";
        var dialog = new ConfirmDialog("删除确认", message, "删除", "取消");
        if (await dialog.ShowDialog<bool>(owner)) await vm.DeleteSelectedAsync();
    }
}
