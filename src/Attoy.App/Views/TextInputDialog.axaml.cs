using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Attoy.App.Views;

public partial class TextInputDialog : Window
{
    public TextInputDialog() : this("名称", string.Empty) { }

    public TextInputDialog(string title, string initialValue)
    {
        InitializeComponent();
        Title = title;
        PromptText.Text = title;
        InputBox.Text = initialValue;
        Opened += (_, _) =>
        {
            InputBox.Focus();
            InputBox.SelectAll();
        };
    }

    private void OnOk(object? sender, RoutedEventArgs e) => Close(InputBox.Text ?? string.Empty);
    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);
}
