using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.Terminal;

namespace Attoy.App.Views;

public partial class TerminalPageView : UserControl
{
    private TerminalSessionViewModel? _viewModel;

    public TerminalPageView()
    {
        InitializeComponent();
        Terminal.Input += OnInput;
        Terminal.Resized += OnResized;
        Terminal.SearchRequested += OpenSearch;
        Terminal.SearchStatusChanged += status => SearchStatusText.Text = status;
        Terminal.FontSizeChanged += OnFontSizeChanged;
        Terminal.ScrollChanged += OnScrollChanged;
        Terminal.LinkHandler = OnLinkHandler;
        Terminal.RemoteFileLocator = OnRemoteFileLocator;
        Terminal.DownloadLinkHandler = OnDownloadLink;
        Terminal.EncodingOptionsProvider = () => _viewModel?.SupportedEncodings ?? [];
        Terminal.EncodingNameProvider = () => _viewModel?.EncodingName ?? string.Empty;
        Terminal.EncodingSetter = name => _viewModel?.SetOutputEncoding(name);
        Terminal.CompatibilityResolver = ResolveInputCompatibilityAsync;
        TerminalScrollBar.ValueChanged += OnScrollBarValueChanged;
        AddHandler(KeyDownEvent, OnTunnelKeyDown, RoutingStrategies.Tunnel);
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnRecordingDragOver);
        AddHandler(DragDrop.DropEvent, OnRecordingDrop);
        DataContextChanged += (_, _) => Attach();
        Loaded += (_, _) =>
        {
            Attach();
            Terminal.Focus();
        };
        Unloaded += (_, _) => Detach();
    }

    private void OnTunnelKeyDown(object? sender, KeyEventArgs e)
    {
        if (_viewModel is { IsDisconnected: true, CanReconnect: true } vm && e.Key == Key.Enter)
        {
            _ = vm.ReconnectAsync();
            e.Handled = true;
        }
    }

    private void OnReconnectOverlayClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is { IsDisconnected: true, CanReconnect: true } vm) _ = vm.ReconnectAsync();
    }

    private void Detach()
    {
        if (_viewModel is not null)
        {
            _viewModel.RedrawRequested -= OnRedraw;
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.TriggerHighlightRequested -= OnTriggerHighlightRequested;
            _viewModel = null;
        }
        Terminal.Terminal = null;
    }

    private void Attach()
    {
        if (_viewModel is not null)
        {
            _viewModel.RedrawRequested -= OnRedraw;
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.TriggerHighlightRequested -= OnTriggerHighlightRequested;
            _viewModel = null;
        }
        if (DataContext is not TerminalSessionViewModel vm) return;
        _viewModel = vm;
        Terminal.Terminal = vm.Engine;
        vm.TriggerHighlightRequested += OnTriggerHighlightRequested;
        Terminal.BlockCommandProvider = index => vm.GetOscCommandBlockText(index)?.Command;
        Terminal.BlockOutputProvider = index => vm.GetOscCommandBlockText(index)?.Output;
        Terminal.ColorScheme = vm.ColorScheme;
        Terminal.Highlighter = vm.Highlighter ?? TerminalHighlighter.Empty;
        Terminal.InlineSuggestion = vm.InlineSuggestion;
        Terminal.PredictedText = vm.PredictedText;
        ApplyPreferences(vm);
        vm.RedrawRequested += OnRedraw;
        vm.PropertyChanged += OnViewModelPropertyChanged;
    }

    private void ApplyPreferences(TerminalSessionViewModel vm)
    {
        var preferences = vm.Preferences;
        Terminal.FontSize = preferences.FontSize;
        Terminal.FontFamilyName = preferences.FontFamily;
        Terminal.CopyOnSelect = preferences.CopyOnSelect;
        Terminal.RightClickPaste = preferences.RightClickPaste;
        Terminal.ClipboardPolicy = preferences.ClipboardPolicy;
        Terminal.InputCompatibilityEnabled = preferences.InputCompatibilityEnabled;
        Terminal.AutoDetectLinks = preferences.AutoDetectLinks;
        Terminal.Padding = preferences.Padding;
        Terminal.LineHeightFactor = preferences.LineHeightFactor;
        Terminal.CursorShape = preferences.CursorShape;
        Terminal.CursorBlink = preferences.CursorBlink;
        Terminal.IntenseBold = preferences.IntenseBold;
        Terminal.BackgroundOpacity = preferences.BackgroundOpacity;
        Terminal.BackgroundImagePath = preferences.BackgroundImagePath;
        Terminal.BackgroundBlur = preferences.BackgroundBlur;
        Terminal.ForceCursorStyle = preferences.ForceCursorStyle;
        Terminal.WordDelimiterCharacters = preferences.WordDelimiters;
        Terminal.Ligatures = preferences.Ligatures;
        Terminal.CursorTrail = preferences.CursorTrail;
        TerminalScrollBar.Width = preferences.ScrollBarWidth;
        UpdateScrollBar(Terminal.ScrollOffset, Terminal.ScrollbackCount);
    }

    private static void OnRecordingDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnRecordingDrop(object? sender, DragEventArgs e)
    {
        var files = e.DataTransfer.TryGetFiles();
        if (files is null) return;
        foreach (var file in files)
        {
            var path = file.TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(path)) continue;
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext is not (".cast" or ".mottyrec")) continue;
            if (TopLevel.GetTopLevel(this) is Window { DataContext: MainWindowViewModel main })
            {
                _ = main.ReplayRecordingFileAsync(path);
                e.Handled = true;
                return;
            }
        }
    }

    private bool _syncingScrollBar;

    private void OnScrollChanged(int offset, int max)
    {
        if (Dispatcher.UIThread.CheckAccess()) UpdateScrollBar(offset, max);
        else Dispatcher.UIThread.Post(() => UpdateScrollBar(offset, max));
    }

    private void UpdateScrollBar(int offset, int max)
    {
        _syncingScrollBar = true;
        try
        {
            TerminalScrollBar.IsVisible = max > 0;
            TerminalScrollBar.Minimum = 0;
            TerminalScrollBar.Maximum = Math.Max(0, max);
            TerminalScrollBar.ViewportSize = Math.Max(1, (_viewModel?.Engine.Rows ?? 24));
            TerminalScrollBar.Value = Math.Clamp(offset, 0, Math.Max(0, max));
        }
        finally { _syncingScrollBar = false; }
    }

    private void OnScrollBarValueChanged(object? sender, Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_syncingScrollBar) return;
        Terminal.ScrollOffset = (int)Math.Round(e.NewValue);
    }

    private async Task<bool> OnLinkHandler(string link)
    {
        if (_viewModel is not SshTerminalViewModel { IsConnected: true }) return false;
        if (!IsRemotePath(link)) return false;
        return await OnRemoteFileLocator(link);
    }

    private async Task<bool> OnRemoteFileLocator(string link)
    {
        if (_viewModel is not SshTerminalViewModel { IsConnected: true }) return false;
        var workspace = this.GetVisualAncestors().OfType<Control>()
            .Select(control => control.DataContext).OfType<TerminalWorkspaceViewModel>().FirstOrDefault();
        if (workspace is null) return false;
        return await workspace.FilePanel.LocateRemotePathAsync(TerminalSearch.StripLineSuffix(link));
    }

    private void OnTriggerHighlightRequested(string text, bool wholeLine) =>
        Terminal.AddTriggerHighlight(text, wholeLine);

    private async Task OnDownloadLink(string link)
    {
        if (_viewModel is not SshTerminalViewModel { IsConnected: true }) return;
        var workspace = this.GetVisualAncestors().OfType<Control>()
            .Select(control => control.DataContext).OfType<TerminalWorkspaceViewModel>().FirstOrDefault();
        if (workspace is null) return;
        await workspace.FilePanel.DownloadRemotePathAsync(TerminalSearch.StripLineSuffix(link));
    }

    private static bool IsRemotePath(string link)
    {
        if (string.IsNullOrWhiteSpace(link)) return false;
        if (link.Contains("://", StringComparison.Ordinal)) return false;
        return link.StartsWith('/') || link.StartsWith("./", StringComparison.Ordinal) || link.StartsWith("../", StringComparison.Ordinal);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_viewModel is not { } vm) return;
        if (e.PropertyName == nameof(TerminalSessionViewModel.Preferences))
        {
            if (Dispatcher.UIThread.CheckAccess()) ApplyPreferences(vm);
            else Dispatcher.UIThread.Post(() => ApplyPreferences(vm));
        }
        else if (e.PropertyName == nameof(TerminalSessionViewModel.ColorScheme))
        {
            if (Dispatcher.UIThread.CheckAccess()) Terminal.ColorScheme = vm.ColorScheme;
            else Dispatcher.UIThread.Post(() => Terminal.ColorScheme = vm.ColorScheme);
        }
        else if (e.PropertyName == nameof(TerminalSessionViewModel.Highlighter))
        {
            var highlighter = vm.Highlighter ?? TerminalHighlighter.Empty;
            if (Dispatcher.UIThread.CheckAccess()) Terminal.Highlighter = highlighter;
            else Dispatcher.UIThread.Post(() => Terminal.Highlighter = highlighter);
        }
    }

    private void OpenSearch()
    {
        SearchBar.IsVisible = true;
        SearchBox.Focus();
        SearchBox.SelectAll();
        Terminal.SetSearch(SearchBox.Text, CaseCheck.IsChecked == true, RegexCheck.IsChecked == true, WordCheck.IsChecked == true);
    }

    private void CloseSearch()
    {
        SearchBar.IsVisible = false;
        Terminal.ClearSearch();
        Terminal.Focus();
    }

    private void OnSearchTextChanged(object? sender, TextChangedEventArgs e) =>
        Terminal.SetSearch(SearchBox.Text, CaseCheck.IsChecked == true, RegexCheck.IsChecked == true, WordCheck.IsChecked == true);

    private void OnSearchOptionChanged(object? sender, RoutedEventArgs e) =>
        Terminal.SetSearch(SearchBox.Text, CaseCheck.IsChecked == true, RegexCheck.IsChecked == true, WordCheck.IsChecked == true);

    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            Terminal.FindNext((e.KeyModifiers & KeyModifiers.Shift) == 0);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            CloseSearch();
            e.Handled = true;
        }
    }

    private void OnSearchPrev(object? sender, RoutedEventArgs e) => Terminal.FindNext(forward: false);
    private void OnSearchNext(object? sender, RoutedEventArgs e) => Terminal.FindNext(forward: true);
    private void OnSearchClose(object? sender, RoutedEventArgs e) => CloseSearch();

    private void OnRedraw()
    {
        if (_viewModel is { } vm && Dispatcher.UIThread.CheckAccess())
        {
            Terminal.InlineSuggestion = vm.InlineSuggestion;
            Terminal.PredictedText = vm.PredictedText;
        }
        else if (_viewModel is { } vm2)
        {
            Dispatcher.UIThread.Post(() =>
            {
                Terminal.InlineSuggestion = vm2.InlineSuggestion;
                Terminal.PredictedText = vm2.PredictedText;
            });
        }
        Terminal.InvalidateVisual();
    }

    private void OnRedrawUnused()
    {
        if (Dispatcher.UIThread.CheckAccess()) Terminal.NotifyOutput();
        else Dispatcher.UIThread.Post(() => Terminal.NotifyOutput());
    }

    private void OnInput(byte[] data)
    {
        var vm = _viewModel;
        if (vm is not null) _ = vm.SendRoutedInputAsync(data);
    }

    private async Task<InputCompatibilityChoice> ResolveInputCompatibilityAsync(string text, IReadOnlyList<InputCompatibilityIssue> issues)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return InputCompatibilityChoice.Cancel;
        var dialog = new InputCompatibilityDialog(text, issues);
        return await dialog.ShowDialog<InputCompatibilityChoice>(owner);
    }

    private TerminalCommandBlock? ResolveCommandBlock(object? sender) =>
        (sender as Control)?.Tag as TerminalCommandBlock ?? _viewModel?.SelectedCommandBlock;

    private async void OnCopyCommandBlockClick(object? sender, RoutedEventArgs e)
    {
        if (ResolveCommandBlock(sender) is not { } block) return;
        var text = string.IsNullOrEmpty(block.Command) ? block.Output : block.Command + "\n" + block.Output;
        await CopyCommandBlockTextAsync(text);
    }

    private async void OnCopyCommandOnlyClick(object? sender, RoutedEventArgs e)
    {
        if (ResolveCommandBlock(sender) is not { } block) return;
        await CopyCommandBlockTextAsync(block.Command);
    }

    private async void OnCopyOutputClick(object? sender, RoutedEventArgs e)
    {
        if (ResolveCommandBlock(sender) is not { } block) return;
        await CopyCommandBlockTextAsync(block.Output);
    }

    private async Task CopyCommandBlockTextAsync(string text)
    {
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is not null) await clipboard.SetTextAsync(text);
        }
        catch (Exception) { }
    }

    private void OnCollapseAllCommandBlocksClick(object? sender, RoutedEventArgs e) => _viewModel?.CollapseAllCommandBlocks();

    private void OnExpandAllCommandBlocksClick(object? sender, RoutedEventArgs e) => _viewModel?.ExpandAllCommandBlocks();

    private void OnClearCommandBlocksClick(object? sender, RoutedEventArgs e) => _viewModel?.ClearCommandBlocks();

    private void OnResized(int columns, int rows) => _viewModel?.Resize(columns, rows);

    private void OnFontSizeChanged(double size) => _viewModel?.ReportFontSizeChanged(size);

    private void OnCancelClick(object? sender, RoutedEventArgs e) => _viewModel?.CancelConnect();

    private async void OnExportDiagnosticsClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is not { CanExportDiagnostics: true } vm) return;
        try
        {
            var path = await Attoy.App.Services.AppFileDialogService.PickSaveFileAsync(TopLevel.GetTopLevel(this),
                Localization.TCurrent("i18n.view.terminal_export_ssh_diagnostics"), $"attoy-diagnostic-{DateTime.Now:yyyyMMdd-HHmmss}.txt", "txt");
            if (!string.IsNullOrEmpty(path)) await vm.ExportDiagnosticsAsync(path);
        }
        catch (Exception) { }
    }

    private void OnReconnectClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is not null) _ = _viewModel.ReconnectAsync();
    }
}
