using System.ComponentModel;
using Avalonia.Controls;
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
        DataContextChanged += (_, _) => Attach();
        Loaded += (_, _) =>
        {
            Attach();
            Terminal.Focus();
        };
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
        vm.RedrawRequested += OnRedraw;
        vm.PropertyChanged += OnViewModelPropertyChanged;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(TerminalSessionViewModel.ColorScheme) || _viewModel is not { } vm) return;
        if (Dispatcher.UIThread.CheckAccess()) Terminal.ColorScheme = vm.ColorScheme;
        else Dispatcher.UIThread.Post(() => Terminal.ColorScheme = vm.ColorScheme);
    }

    private void OnRedraw()
    {
        if (Dispatcher.UIThread.CheckAccess()) Terminal.NotifyOutput();
        else Dispatcher.UIThread.Post(() => Terminal.NotifyOutput());
    }

    private void OnInput(byte[] data)
    {
        var vm = _viewModel;
        if (vm is not null) _ = vm.SendInputAsync(data);
    }

    private void OnResized(int columns, int rows) => _viewModel?.Resize(columns, rows);
}
