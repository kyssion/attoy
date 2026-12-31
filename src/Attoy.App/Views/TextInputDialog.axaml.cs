using Attoy.App.Services;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Attoy.App.Views;

public partial class TextInputDialog : Window
{
    public TextInputDialog() : this(Localization.TCurrent("i18n.view.text_input_default_title"), string.Empty) { }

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
