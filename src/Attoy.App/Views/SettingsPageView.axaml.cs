using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Interactivity;
using Avalonia.Input;
using Attoy.App.ViewModels;
using Attoy.App.Services;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System.ComponentModel;

namespace Attoy.App.Views;

public partial class SettingsPageView : UserControl
{
    private SettingsPageViewModel? _subscribedViewModel;

    public SettingsPageView()
    {
        InitializeComponent();
        DataContextChanged += OnSettingsDataContextChanged;
    }

    private void OnSettingsDataContextChanged(object? sender, EventArgs e)
    {
        if (_subscribedViewModel is not null)
            _subscribedViewModel.PropertyChanged -= OnSettingsPropertyChanged;
        _subscribedViewModel = DataContext as SettingsPageViewModel;
        if (_subscribedViewModel is not null)
            _subscribedViewModel.PropertyChanged += OnSettingsPropertyChanged;
    }

    private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(SettingsPageViewModel.LocatedSettingKey)
            or nameof(SettingsPageViewModel.SelectedCategory)
            or nameof(SettingsPageViewModel.TerminalSubpage))) return;
        if (DataContext is not SettingsPageViewModel vm || string.IsNullOrWhiteSpace(vm.LocatedSettingKey)) return;
        Dispatcher.UIThread.Post(() => FocusLocatedSetting(vm), DispatcherPriority.Background);
    }

    private void FocusLocatedSetting(SettingsPageViewModel vm)
    {
        var cardName = vm.SelectedCategory?.Id switch
        {
            "appearance" => "AppearanceCard",
            "terminal" => "TerminalCard",
            "connection" => "ConnectionCard",
            "files" => "FilesCard",
            "general" => "GeneralCard",
            "management" => "ManagementCard",
            "backup-sync" => "BackupSyncCard",
            "ai" => "AiCard",
            "mcp" => "McpCard",
            "security" => "SecurityCard",
            "shortcuts" => "ShortcutsCard",
            "updates" => "UpdatesCard",
            "about" => "AboutCard",
            _ => null,
        };
        if (cardName is null) return;
        var card = this.FindControl<Control>(cardName);
        if (card is null) return;
        card.BringIntoView();
        var target = card.GetVisualDescendants().OfType<Control>()
            .FirstOrDefault(control => control.Focusable && control.IsEffectivelyVisible &&
                control is TextBox or ComboBox or CheckBox or ListBox)
            ?? card.GetVisualDescendants().OfType<Control>()
                .FirstOrDefault(control => control.Focusable && control.IsEffectivelyVisible);
        target?.Focus();
    }

    private static readonly DataFormat<string> HighlightDragFormat = DataFormat.CreateInProcessFormat<string>("attoy-highlight-rule");
    private string? _highlightDragId;
    private Point _highlightPressPoint;
    private PointerPressedEventArgs? _highlightPressArgs;
    private bool _highlightDragging;

    private void OnHighlightPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control { DataContext: HighlightRuleListItem item } control) return;
        _highlightDragId = item.Id;
        _highlightPressPoint = e.GetPosition(this);
        _highlightPressArgs = e;
        _highlightDragging = false;
    }

    private async void OnHighlightPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_highlightDragId is null || _highlightDragging || _highlightPressArgs is null) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var point = e.GetPosition(this);
        if (Math.Abs(point.X - _highlightPressPoint.X) < 6 && Math.Abs(point.Y - _highlightPressPoint.Y) < 6) return;
        _highlightDragging = true;
        try
        {
            var data = new DataTransfer();
            data.Add(DataTransferItem.Create(HighlightDragFormat, _highlightDragId));
            await DragDrop.DoDragDropAsync(_highlightPressArgs, data, DragDropEffects.Move);
        }
        catch (Exception) { }
        _highlightDragId = null;
        _highlightPressArgs = null;
        _highlightDragging = false;
    }

    private void OnHighlightDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.DataTransfer.Contains(HighlightDragFormat) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnHighlightDrop(object? sender, DragEventArgs e)
    {
        if (e.DataTransfer.TryGetValue(HighlightDragFormat) is not { Length: > 0 } sourceId) return;
        if (e.Source is Control { DataContext: HighlightRuleListItem target } && DataContext is SettingsPageViewModel vm)
            vm.Automation.ReorderHighlightRule(sourceId, target.Id);
        e.Handled = true;
    }

    private void OnResetCurrentCategory(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsPageViewModel vm) vm.ResetCurrentCategory();
    }

    private async void OnImportHighlightsClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsPageViewModel vm) return;
        var path = await AppFileDialogService.PickOpenFileAsync(TopLevel.GetTopLevel(this), Localization.TCurrent("settings.dialog.import_highlights"));
        if (!string.IsNullOrEmpty(path)) vm.Automation.ImportHighlightRules(path);
    }

    private async void OnImportThemeClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsPageViewModel vm) return;
        var path = await AppFileDialogService.PickOpenFileAsync(TopLevel.GetTopLevel(this), Localization.TCurrent("settings.dialog.import_theme"),
            filters: [AppFileDialogService.FileType("Xresources", "*.xresources", "*.Xresources", "*.txt")]);
        if (!string.IsNullOrEmpty(path)) vm.Theme.ImportThemeFile(path);
    }

    private void OnOpenDataDirectoryClick(object? sender, RoutedEventArgs e) => (DataContext as SettingsPageViewModel)?.About.OpenDataDirectory();
    private void OnOpenLogDirectoryClick(object? sender, RoutedEventArgs e) => (DataContext as SettingsPageViewModel)?.About.OpenLogDirectory();

    private async void OnExportLogsClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsPageViewModel vm) return;
        var path = await AppFileDialogService.PickSaveFileAsync(TopLevel.GetTopLevel(this), Localization.TCurrent("settings.dialog.export_logs"),
            $"attoy-logs-{DateTime.Now:yyyyMMdd-HHmmss}.zip", "zip");
        if (string.IsNullOrEmpty(path)) return;
        vm.About.ExportLogBundle(path, $"Attoy {vm.Version}\nDataDirectory: {vm.DataDirectory}\nLogDirectory: {vm.LogDirectory}\n");
    }

    private void OnRefreshVaultEntriesClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsPageViewModel vm) vm.RefreshVaultEntries();
    }

    private async void OnPickDownloadDirectoryClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsPageViewModel vm) return;
        var path = await AppFileDialogService.PickFolderAsync(TopLevel.GetTopLevel(this), Localization.TCurrent("settings.dialog.pick_download_dir"));
        if (!string.IsNullOrEmpty(path)) vm.SftpDownloadDirectory = path;
    }

    private async void OnImportTriggersClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsPageViewModel vm) return;
        var path = await AppFileDialogService.PickOpenFileAsync(TopLevel.GetTopLevel(this), Localization.TCurrent("settings.dialog.import_triggers"));
        if (!string.IsNullOrEmpty(path)) vm.Automation.ImportTriggerRules(path);
    }

    private async void OnExportTriggersClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsPageViewModel vm) return;
        var path = await AppFileDialogService.PickSaveFileAsync(TopLevel.GetTopLevel(this), Localization.TCurrent("settings.dialog.export_triggers"), "attoy-triggers.json", "json");
        if (!string.IsNullOrEmpty(path)) vm.Automation.ExportTriggerRules(path);
    }

    private async void OnExportHighlightsClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsPageViewModel vm) return;
        var path = await AppFileDialogService.PickSaveFileAsync(TopLevel.GetTopLevel(this), Localization.TCurrent("settings.dialog.export_highlights"), "attoy-highlights.json", "json");
        if (!string.IsNullOrEmpty(path)) vm.Automation.ExportHighlightRules(path);
    }

    private async void OnExportBackupClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsPageViewModel vm) return;
        var top = TopLevel.GetTopLevel(this);
        var path = await AppFileDialogService.PickSaveFileAsync(top, Localization.TCurrent("settings.dialog.export_backup"),
            $"attoy-backup-{DateTime.Now:yyyyMMdd-HHmmss}.attoybak", "attoybak");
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
        var path = await AppFileDialogService.PickOpenFileAsync(top, Localization.TCurrent("settings.dialog.import_backup"),
            filters: [AppFileDialogService.FileType(Localization.TCurrent("settings.dialog.backup_filter"), "*.attoybak")]);
        if (string.IsNullOrEmpty(path)) return;
        if (top is not Window owner) return;
        var dialog = new BackupPasswordDialog(BackupPasswordMode.Import);
        var password = await dialog.ShowDialog<string?>(owner);
        if (password is null) return;
        var confirm = new ConfirmDialog(
            Localization.TCurrent("settings.dialog.import_backup"),
            Localization.TCurrent("settings.dialog.import_backup_confirm_message"),
            Localization.TCurrent("settings.dialog.import_action"), Localization.TCurrent("settings.dialog.cancel"));
        if (!await confirm.ShowDialog<bool>(owner)) return;
        vm.ImportBackup(path, password);
    }

    private async void OnImportMottyClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsPageViewModel vm) return;
        var path = await AppFileDialogService.PickFolderAsync(TopLevel.GetTopLevel(this), Localization.TCurrent("settings.dialog.pick_motty_dir"));
        if (string.IsNullOrEmpty(path)) return;
        vm.ImportMottyData(path);
    }

    private async Task<string?> PickColorAsync(string title, string initial)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return null;
        var dialog = new ColorPickerDialog(title, initial);
        return await dialog.ShowDialog<string?>(owner);
    }

    private async void OnPickLogoColor(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsPageViewModel vm) return;
        if (await PickColorAsync(Localization.TCurrent("settings.dialog.pick_logo_color"), vm.Theme.LogoColor) is { Length: > 0 } color) vm.Theme.LogoColor = color;
    }

    private async void OnPickThemeBackgroundColor(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsPageViewModel vm) return;
        if (await PickColorAsync(Localization.TCurrent("settings.dialog.pick_theme_background"), vm.Theme.ThemeEditorBackground) is { Length: > 0 } color) vm.Theme.ThemeEditorBackground = color;
    }

    private async void OnPickThemeForegroundColor(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsPageViewModel vm) return;
        if (await PickColorAsync(Localization.TCurrent("settings.dialog.pick_theme_foreground"), vm.Theme.ThemeEditorForeground) is { Length: > 0 } color) vm.Theme.ThemeEditorForeground = color;
    }

    private async void OnPickThemeCursorColor(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsPageViewModel vm) return;
        if (await PickColorAsync(Localization.TCurrent("settings.dialog.pick_terminal_cursor"), vm.Theme.ThemeEditorCursor) is { Length: > 0 } color) vm.Theme.ThemeEditorCursor = color;
    }

    private async void OnPickThemeSelectionColor(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsPageViewModel vm) return;
        if (await PickColorAsync(Localization.TCurrent("settings.dialog.pick_terminal_selection"), string.IsNullOrWhiteSpace(vm.Theme.ThemeEditorSelection) ? "#264F78" : vm.Theme.ThemeEditorSelection) is { Length: > 0 } color) vm.Theme.ThemeEditorSelection = color;
    }

    private async void OnPickHighlightColor(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsPageViewModel vm) return;
        if (await PickColorAsync(Localization.TCurrent("settings.dialog.pick_highlight_color"), vm.Automation.HighlightColor.StartsWith('#') ? vm.Automation.HighlightColor : ColorPickerDialog.Normalize(
                Attoy.Core.Highlights.HighlightColor.Parse(vm.Automation.HighlightColor) is var rgb ? $"#{rgb.R:X2}{rgb.G:X2}{rgb.B:X2}" : "#FFFF00")) is { Length: > 0 } color)
            vm.Automation.HighlightColor = color;
    }
}
