using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Attoy.App.Views;

public partial class FileDiffWindow : Window
{
    public FileDiffWindow()
    {
        InitializeComponent();
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
