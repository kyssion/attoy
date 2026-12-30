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

    public VaultPasswordDialog(VaultPasswordDialogMode mode, string? initialError = null, string subject = "保险库")
    {
        _mode = mode;
        InitializeComponent();
        switch (mode)
        {
            case VaultPasswordDialogMode.Unlock:
                Title = Localization.FormatCurrent("vault_password.unlock_title_format", "解锁{0}", subject);
                HeaderText.Text = Title;
                SubText.Text = Localization.FormatCurrent("vault_password.unlock_subtitle_format", "输入主密码以解锁{0}。", subject);
                CurrentPanel.IsVisible = true;
                CurrentLabel.Text = Localization.TCurrent("vault_password.current_master", "主密码");
                NewPanel.IsVisible = false;
                PrimaryButton.Content = Localization.TCurrent("vault_password.unlock", "解锁");
                break;
            case VaultPasswordDialogMode.Set:
                Title = Localization.FormatCurrent("vault_password.set_title_format", "设置{0}主密码", subject);
                HeaderText.Text = Title;
                SubText.Text = Localization.FormatCurrent("vault_password.set_subtitle_format", "设置后，锁定{0}时需使用主密码解锁。主密码至少 8 个字符，遗失后无法恢复。", subject);
                CurrentPanel.IsVisible = false;
                NewPanel.IsVisible = true;
                NewLabel.Text = Localization.TCurrent("vault_password.new_master", "新主密码");
                PrimaryButton.Content = Localization.TCurrent("vault_password.set", "设置主密码");
                break;
            default:
                Title = Localization.FormatCurrent("vault_password.change_title_format", "修改{0}主密码", subject);
                HeaderText.Text = Title;
                SubText.Text = Localization.TCurrent("vault_password.change_subtitle", "先输入当前主密码进行验证，再设置新的主密码（至少 8 个字符）。");
                CurrentPanel.IsVisible = true;
                CurrentLabel.Text = Localization.TCurrent("vault_password.current_master_label", "当前主密码");
                NewPanel.IsVisible = true;
                NewLabel.Text = Localization.TCurrent("vault_password.new_master", "新主密码");
                PrimaryButton.Content = Localization.TCurrent("vault_password.change", "修改主密码");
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
                ShowError(Localization.TCurrent("vault_password.error_required", "请输入主密码。"));
                return;
            }
            Close(new VaultPasswordSubmission(current, null));
            return;
        }

        if (_mode == VaultPasswordDialogMode.Change && string.IsNullOrEmpty(CurrentBox.Text))
        {
            ShowError(Localization.TCurrent("vault_password.error_current_required", "请输入当前主密码。"));
            return;
        }
        var next = NewBox.Text ?? string.Empty;
        var confirm = ConfirmBox.Text ?? string.Empty;
        if (next.Length < 8)
        {
            ShowError(Localization.TCurrent("vault_password.error_min", "新主密码至少需要 8 个字符。"));
            return;
        }
        if (!string.Equals(next, confirm, StringComparison.Ordinal))
        {
            ShowError(Localization.TCurrent("vault_password.error_mismatch", "两次输入的新主密码不一致。"));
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
