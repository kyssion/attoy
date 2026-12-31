using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia;
using Attoy.App.ViewModels;
using Attoy.App.Services;
using Avalonia.Input;

namespace Attoy.App.Views;

public partial class FilePanelView : UserControl
{
    public FilePanelView()
    {
        InitializeComponent();
    }

    private static readonly DataFormat<string> SftpToolbarDragFormat = DataFormat.CreateInProcessFormat<string>("attoy-sftp-toolbar-item");
    private ToolbarItemState? _sftpToolbarDragItem;
    private Point _sftpToolbarPressPoint;
    private PointerPressedEventArgs? _sftpToolbarPressArgs;

    private async void OnEnableSudo(object? sender, RoutedEventArgs e) => await RequestEnableSudoAsync();

    private async Task RequestEnableSudoAsync()
    {
        if (DataContext is not FilePanelViewModel panel) return;
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var dialog = new PasswordInputDialog(Localization.TCurrent("i18n.view.file_panel_sudo_password_prompt"));
        var password = await dialog.ShowDialog<string?>(owner);
        if (!string.IsNullOrEmpty(password)) await panel.EnableSudoAsync(password);
    }

    private void OnSftpToolbarItemClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: ToolbarItemState item } || DataContext is not FilePanelViewModel panel) return;
        switch (item.Id)
        {
            case "sftp.refresh": panel.RefreshBothCommand.Execute(null); break;
            case "sftp.upload": panel.UploadCommand.Execute(null); break;
            case "sftp.download": panel.DownloadCommand.Execute(null); break;
            case "sftp.sudo":
                if (panel.IsSudoElevated) _ = panel.DisableSudoAsync();
                else _ = RequestEnableSudoAsync();
                break;
            case "sftp.local": panel.ShowLocalPanelCommand.Execute(null); break;
            case "sftp.remote": panel.ShowRemotePanelCommand.Execute(null); break;
        }
    }

    private void OnSftpToolbarItemPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control { DataContext: ToolbarItemState item } control) return;
        if (e.GetCurrentPoint(control).Properties.IsRightButtonPressed && DataContext is FilePanelViewModel { Toolbar: { } toolbar })
        {
            var menu = new ContextMenu();
            foreach (var zone in ToolbarDockController.Zones)
            {
                var copy = zone;
                var entry = new MenuItem { Header = Localization.FormatCurrent("toolbar.move_to_zone_format", zone), IsChecked = item.Zone == zone };
                entry.Click += (_, _) => toolbar.Move(item.Id, copy);
                menu.Items.Add(entry);
            }
            var hide = new MenuItem { Header = Localization.TCurrent("toolbar.hide_button") };
            hide.Click += (_, _) => toolbar.Hide(item.Id);
            menu.Items.Add(hide);
            var reset = new MenuItem { Header = Localization.TCurrent("toolbar.reset_layout") };
            reset.Click += (_, _) => toolbar.Reset();
            menu.Items.Add(reset);
            control.ContextMenu = menu;
            menu.Open(control);
            e.Handled = true;
            return;
        }
        _sftpToolbarDragItem = item;
        _sftpToolbarPressPoint = e.GetPosition(this);
        _sftpToolbarPressArgs = e;
    }

    private async void OnSftpToolbarItemPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_sftpToolbarDragItem is null || _sftpToolbarPressArgs is null) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) { _sftpToolbarDragItem = null; return; }
        var point = e.GetPosition(this);
        if (Math.Abs(point.X - _sftpToolbarPressPoint.X) < 8 && Math.Abs(point.Y - _sftpToolbarPressPoint.Y) < 8) return;
        var item = _sftpToolbarDragItem;
        var args = _sftpToolbarPressArgs;
        _sftpToolbarDragItem = null;
        _sftpToolbarPressArgs = null;
        try
        {
            var data = new DataTransfer();
            data.Add(DataTransferItem.Create(SftpToolbarDragFormat, item.Id));
            await DragDrop.DoDragDropAsync(args, data, DragDropEffects.Move);
        }
        catch (Exception) { }
    }

    private void OnSftpToolbarDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.DataTransfer.Contains(SftpToolbarDragFormat) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnSftpToolbarDrop(object? sender, DragEventArgs e)
    {
        if (e.DataTransfer.TryGetValue(SftpToolbarDragFormat) is not { Length: > 0 } id || DataContext is not FilePanelViewModel { Toolbar: { } toolbar } panel) return;
        var zone = (sender as Control)?.Tag as string ?? "top-left";
        if (!toolbar.Move(id, zone)) panel.StatusMessage = !string.IsNullOrWhiteSpace(toolbar.LastError) ? toolbar.LastError : Localization.TCurrent("i18n.view.file_panel_toolbar_move_failed");
        e.Handled = true;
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
            panel.StatusMessage = Localization.TCurrent("i18n.view.file_panel_save_as_requires_ssh");
            return;
        }
        var selected = remote.GetSelectedEntries();
        if (selected.Count != 1 || selected[0].IsDirectory)
        {
            panel.StatusMessage = Localization.TCurrent("i18n.view.file_panel_save_as_single_file_only");
            return;
        }
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        var item = selected[0];
        var extension = Path.GetExtension(item.Name).TrimStart('.');
        var path = await AppFileDialogService.PickSaveFileAsync(top, Localization.TCurrent("i18n.view.file_panel_save_as"), item.Name,
            string.IsNullOrEmpty(extension) ? null : extension);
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
