using Avalonia.Controls;
using Avalonia.Interactivity;
using Attoy.App.ViewModels;

namespace Attoy.App.Views;

public partial class SettingsPageView : UserControl
{
    public SettingsPageView()
    {
        InitializeComponent();
    }

    private void OnResetCurrentCategory(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsPageViewModel vm) vm.ResetCurrentCategory();
    }
}
