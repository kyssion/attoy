using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Attoy.App.Views;

public partial class ImagePreviewWindow : Window
{
    public ImagePreviewWindow()
    {
        InitializeComponent();
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
