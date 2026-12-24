using Avalonia.Controls;
using Avalonia.Interactivity;
using Attoy.App.ViewModels;

namespace Attoy.App.Views;

public partial class TerminalWorkspaceView : UserControl
{
    public TerminalWorkspaceView()
    {
        InitializeComponent();
    }

    private void OnCloseTab(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: TerminalSessionViewModel tab } &&
            DataContext is TerminalWorkspaceViewModel workspace)
        {
            workspace.CloseTab(tab);
            e.Handled = true;
        }
    }
}
