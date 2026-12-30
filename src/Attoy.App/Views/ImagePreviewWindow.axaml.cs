using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Attoy.App.ViewModels;

namespace Attoy.App.Views;

public partial class ImagePreviewWindow : Window
{
    private bool _panning;
    private Point _panStart;
    private Vector _scrollStart;
    private IPointer? _panPointer;

    public ImagePreviewWindow()
    {
        InitializeComponent();
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();

    private void OnImagePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(ImageScroll).Properties.IsLeftButtonPressed) return;
        if (DataContext is not ImagePreviewViewModel { HasImage: true }) return;
        _panning = true;
        _panStart = e.GetPosition(ImageScroll);
        _scrollStart = ImageScroll.Offset;
        _panPointer = e.Pointer;
        e.Pointer.Capture(ImageScroll);
        e.Handled = true;
    }

    private void OnImagePointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_panning) return;
        var point = e.GetPosition(ImageScroll);
        ImageScroll.Offset = new Vector(
            Math.Max(0, _scrollStart.X - (point.X - _panStart.X)),
            Math.Max(0, _scrollStart.Y - (point.Y - _panStart.Y)));
        e.Handled = true;
    }

    private void OnImagePointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_panning) return;
        _panning = false;
        try { _panPointer?.Capture(null); } catch (Exception) { }
        _panPointer = null;
    }

    private void OnImagePointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        _panning = false;
        _panPointer = null;
    }

    private void OnImagePointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (DataContext is not ImagePreviewViewModel vm) return;
        if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) == 0) return;
        vm.SetZoom(vm.Zoom + (e.Delta.Y > 0 ? 0.25 : -0.25));
        e.Handled = true;
    }
}
