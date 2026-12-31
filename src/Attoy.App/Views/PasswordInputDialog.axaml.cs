using Attoy.App.Services;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Attoy.App.Views;

public partial class PasswordInputDialog : Window
{
    public PasswordInputDialog() : this(Localization.TCurrent("i18n.view.password_dialog_default_prompt")) { }

    public PasswordInputDialog(string prompt)
    {
        InitializeComponent();
        PromptText.Text = prompt;
        Opened += (_, _) => PasswordBox.Focus();
    }

    private void OnOk(object? sender, RoutedEventArgs e) => Close(PasswordBox.Text ?? string.Empty);
    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);
}
