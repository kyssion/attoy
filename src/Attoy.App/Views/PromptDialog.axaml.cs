using Avalonia.Controls;
using Avalonia.Interactivity;
using Attoy.App.Services;
using Attoy.Protocols.Ssh;

namespace Attoy.App.Views;

/// <summary>Asks for a password or keyboard-interactive answer during authentication.</summary>
public partial class PromptDialog : Window
{
    public PromptDialog() : this(new SshPrompt("host", 22, "user", "Password:", true, 1)) { }

    public PromptDialog(SshPrompt prompt)
    {
        InitializeComponent();
        HeaderText.Text = $"{prompt.User}@{prompt.Host}:{prompt.Port}" + (prompt.Attempt > 1 ? Localization.FormatCurrent("i18n.view.prompt_attempt_suffix_format", prompt.Attempt) : "");
        PromptText.Text = string.IsNullOrWhiteSpace(prompt.Title)
            ? prompt.Prompt
            : $"{prompt.Title}\n{prompt.Prompt}";
        if (prompt.IsSecret) InputBox.PasswordChar = '●';
        Opened += (_, _) => InputBox.Focus();
    }

    private void OnOk(object? sender, RoutedEventArgs e) => Close(InputBox.Text ?? string.Empty);
    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);
}
