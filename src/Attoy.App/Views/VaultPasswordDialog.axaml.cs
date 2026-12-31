using Avalonia.Controls;
using Avalonia.Interactivity;
using Attoy.App.Services;

namespace Attoy.App.Views;

public enum VaultPasswordDialogMode
{
    Unlock,
    Set,
    Change,
}

/// <summary>Result of the vault password dialog. Unlock uses CurrentPassword; Set/Change use NewPassword.</summary>
public sealed record VaultPasswordSubmission(string? CurrentPassword, string? NewPassword);

public partial class VaultPasswordDialog : Window
{
    private readonly VaultPasswordDialogMode _mode;

    public VaultPasswordDialog() : this(VaultPasswordDialogMode.Unlock) { }

    public VaultPasswordDialog(VaultPasswordDialogMode mode, string? initialError = null, string? subject = null)
    {
        _mode = mode;
        subject ??= Localization.TCurrent("i18n.view.vault_default_subject");
        InitializeComponent();
        switch (mode)
        {
            case VaultPasswordDialogMode.Unlock:
                Title = Localization.FormatCurrent("vault_password.unlock_title_format", subject);
                HeaderText.Text = Title;
                SubText.Text = Localization.FormatCurrent("vault_password.unlock_subtitle_format", subject);
                CurrentPanel.IsVisible = true;
                CurrentLabel.Text = Localization.TCurrent("vault_password.current_master");
                NewPanel.IsVisible = false;
                PrimaryButton.Content = Localization.TCurrent("vault_password.unlock");
                break;
            case VaultPasswordDialogMode.Set:
                Title = Localization.FormatCurrent("vault_password.set_title_format", subject);
                HeaderText.Text = Title;
                SubText.Text = Localization.FormatCurrent("vault_password.set_subtitle_format", subject);
                CurrentPanel.IsVisible = false;
                NewPanel.IsVisible = true;
                NewLabel.Text = Localization.TCurrent("vault_password.new_master");
                PrimaryButton.Content = Localization.TCurrent("vault_password.set");
                break;
            default:
                Title = Localization.FormatCurrent("vault_password.change_title_format", subject);
                HeaderText.Text = Title;
                SubText.Text = Localization.TCurrent("vault_password.change_subtitle");
                CurrentPanel.IsVisible = true;
                CurrentLabel.Text = Localization.TCurrent("vault_password.current_master_label");
                NewPanel.IsVisible = true;
                NewLabel.Text = Localization.TCurrent("vault_password.new_master");
                PrimaryButton.Content = Localization.TCurrent("vault_password.change");
                break;
        }
        if (!string.IsNullOrEmpty(initialError)) ShowError(initialError);
        Opened += (_, _) =>
        {
            if (CurrentPanel.IsVisible) CurrentBox.Focus();
            else NewBox.Focus();
        };
    }

    private void OnSubmit(object? sender, RoutedEventArgs e)
    {
        if (_mode == VaultPasswordDialogMode.Unlock)
        {
            var current = CurrentBox.Text ?? string.Empty;
            if (current.Length == 0)
            {
                ShowError(Localization.TCurrent("vault_password.error_required"));
                return;
            }
            Close(new VaultPasswordSubmission(current, null));
            return;
        }

        if (_mode == VaultPasswordDialogMode.Change && string.IsNullOrEmpty(CurrentBox.Text))
        {
            ShowError(Localization.TCurrent("vault_password.error_current_required"));
            return;
        }
        var next = NewBox.Text ?? string.Empty;
        var confirm = ConfirmBox.Text ?? string.Empty;
        if (next.Length < 8)
        {
            ShowError(Localization.TCurrent("vault_password.error_min"));
            return;
        }
        if (!string.Equals(next, confirm, StringComparison.Ordinal))
        {
            ShowError(Localization.TCurrent("vault_password.error_mismatch"));
            return;
        }
        Close(new VaultPasswordSubmission(
            _mode == VaultPasswordDialogMode.Change ? CurrentBox.Text : null,
            next));
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.IsVisible = true;
    }
}
