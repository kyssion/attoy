using Attoy.App.ViewModels;
using Avalonia.Controls;

namespace Attoy.App.Views;

public partial class TransferCenterWindow : Window
{
    public TransferCenterWindow()
    {
        InitializeComponent();
        Closed += (_, _) =>
        {
            if (DataContext is IDisposable disposable) disposable.Dispose();
        };
    }
}
