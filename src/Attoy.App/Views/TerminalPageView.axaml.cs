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
            _viewModel = null;
        }
        if (DataContext is not TerminalSessionViewModel vm) return;
        _viewModel = vm;
        Terminal.Terminal = vm.Engine;
        vm.RedrawRequested += OnRedraw;
    }

    private void OnRedraw()
    {
        if (Dispatcher.UIThread.CheckAccess()) Terminal.InvalidateVisual();
        else Dispatcher.UIThread.Post(() => Terminal.InvalidateVisual());
    }

    private void OnInput(byte[] data)
    {
        var vm = _viewModel;
        if (vm is not null) _ = vm.SendInputAsync(data);
    }

    private void OnResized(int columns, int rows) => _viewModel?.Resize(columns, rows);
}
