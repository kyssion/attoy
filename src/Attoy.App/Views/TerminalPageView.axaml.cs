using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Attoy.App.ViewModels;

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
        DataContextChanged += (_, _) => Attach();
        Loaded += (_, _) =>
        {
            Attach();
            Terminal.Focus();
        };
        Unloaded += (_, _) => Detach();
    }

    private void Detach()
    {
        if (_viewModel is not null)
        {
            _viewModel.RedrawRequested -= OnRedraw;
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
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
            _viewModel = null;
        }
        if (DataContext is not TerminalSessionViewModel vm) return;
        _viewModel = vm;
        Terminal.Terminal = vm.Engine;
        Terminal.ColorScheme = vm.ColorScheme;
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
        Terminal.Padding = preferences.Padding;
        Terminal.LineHeightFactor = preferences.LineHeightFactor;
        Terminal.CursorShape = preferences.CursorShape;
        Terminal.CursorBlink = preferences.CursorBlink;
        Terminal.IntenseBold = preferences.IntenseBold;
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
        if (Dispatcher.UIThread.CheckAccess()) Terminal.NotifyOutput();
        else Dispatcher.UIThread.Post(() => Terminal.NotifyOutput());
    }

    private void OnInput(byte[] data)
    {
        var vm = _viewModel;
        if (vm is not null) _ = vm.SendRoutedInputAsync(data);
    }

    private void OnResized(int columns, int rows) => _viewModel?.Resize(columns, rows);

    private void OnCancelClick(object? sender, RoutedEventArgs e) => _viewModel?.CancelConnect();

    private void OnReconnectClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is not null) _ = _viewModel.ReconnectAsync();
    }
}
