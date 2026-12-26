using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Attoy.App.Views;

public partial class FilePropertiesWindow : Window
{
    public FilePropertiesWindow()
    {
        InitializeComponent();
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
