using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Attoy.App.ViewModels;

namespace Attoy.App.Views;

public partial class NewTabDialog : Window
{
    public NewTabDialog() : this(new NewTabPickerViewModel(
        new Attoy.Core.Hosts.HostCatalog(Attoy.Infrastructure.Storage.ConfigStore.Open(
            Path.Combine(Path.GetTempPath(), "attoy-newtab-" + Guid.NewGuid().ToString("N") + ".db"))), [])) { }

    public NewTabDialog(NewTabPickerViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        Opened += (_, _) => SearchBox.Focus();
    }

    private NewTabPickerViewModel? Vm => DataContext as NewTabPickerViewModel;

    private void OnOpen(object? sender, RoutedEventArgs e) => Confirm();

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);

    private void Confirm()
    {
        var selection = Vm?.Confirm();
        if (selection is not null) Close(selection);
    }

    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            Confirm();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            Close(null);
            e.Handled = true;
        }
    }

    private void OnEntryDoubleTapped(object? sender, TappedEventArgs e) => Confirm();
}
