using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Attoy.App.ViewModels;

namespace Attoy.App.Views;

public partial class FilePanelView : UserControl
{
    public FilePanelView()
    {
        InitializeComponent();
    }

    private async void OnEnableSudo(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not FilePanelViewModel panel) return;
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var dialog = new PasswordInputDialog("输入远程账户的 sudo 密码（密码仅保存在当前会话内存，不写入配置或日志）");
        var password = await dialog.ShowDialog<string?>(owner);
        if (!string.IsNullOrEmpty(password)) await panel.EnableSudoAsync(password);
    }

    private async void OnDisableSudo(object? sender, RoutedEventArgs e)
    {
        if (DataContext is FilePanelViewModel panel) await panel.DisableSudoAsync();
    }

    private async void OnSaveAs(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not FilePanelViewModel panel) return;
        if (!panel.HasRemote || panel.RemoteBrowser is not { } remote)
        {
            panel.StatusMessage = "请先连接 SSH 会话后再另存为。";
            return;
        }
        var selected = remote.GetSelectedEntries();
        if (selected.Count != 1 || selected[0].IsDirectory)
        {
            panel.StatusMessage = "另存为仅支持选择单个远程文件；文件夹或多个文件请使用“下载选中”。";
            return;
        }
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        var item = selected[0];
        var extension = Path.GetExtension(item.Name).TrimStart('.');
        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "另存为",
            SuggestedFileName = item.Name,
            DefaultExtension = string.IsNullOrEmpty(extension) ? null : extension,
            ShowOverwritePrompt = true,
        });
        var path = file?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(path)) await panel.DownloadSelectedAsAsync(path);
    }

    private void OnCancelTransfer(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: TransferItem item } && DataContext is FilePanelViewModel panel)
            panel.CancelTransfer(item);
    }

    private void OnRetryTransfer(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: TransferItem item } && DataContext is FilePanelViewModel panel)
            panel.RetryTransfer(item);
    }

    private void OnPauseTransfer(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: TransferItem item } && DataContext is FilePanelViewModel panel)
            panel.PauseTransfer(item);
    }

    private void OnResumeTransfer(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: TransferItem item } && DataContext is FilePanelViewModel panel)
            panel.ResumeTransfer(item);
    }
}
