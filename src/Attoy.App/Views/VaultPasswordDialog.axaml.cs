using Avalonia.Controls;
using Avalonia.Interactivity;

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
                Title = $"解锁{subject}";
                HeaderText.Text = $"解锁{subject}";
                SubText.Text = $"输入主密码以解锁{subject}。";
                CurrentPanel.IsVisible = true;
                CurrentLabel.Text = "主密码";
                NewPanel.IsVisible = false;
                PrimaryButton.Content = "解锁";
                break;
            case VaultPasswordDialogMode.Set:
                Title = $"设置{subject}主密码";
                HeaderText.Text = $"设置{subject}主密码";
                SubText.Text = $"设置后，锁定{subject}时需使用主密码解锁。主密码至少 8 个字符，遗失后无法恢复。";
                CurrentPanel.IsVisible = false;
                NewPanel.IsVisible = true;
                NewLabel.Text = "新主密码";
                PrimaryButton.Content = "设置主密码";
                break;
            default:
                Title = $"修改{subject}主密码";
                HeaderText.Text = $"修改{subject}主密码";
                SubText.Text = "先输入当前主密码进行验证，再设置新的主密码（至少 8 个字符）。";
                CurrentPanel.IsVisible = true;
                CurrentLabel.Text = "当前主密码";
                NewPanel.IsVisible = true;
                NewLabel.Text = "新主密码";
                PrimaryButton.Content = "修改主密码";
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
                ShowError("请输入主密码。");
                return;
            }
            Close(new VaultPasswordSubmission(current, null));
            return;
        }

        if (_mode == VaultPasswordDialogMode.Change && string.IsNullOrEmpty(CurrentBox.Text))
        {
            ShowError("请输入当前主密码。");
            return;
        }
        var next = NewBox.Text ?? string.Empty;
        var confirm = ConfirmBox.Text ?? string.Empty;
        if (next.Length < 8)
        {
            ShowError("新主密码至少需要 8 个字符。");
            return;
        }
        if (!string.Equals(next, confirm, StringComparison.Ordinal))
        {
            ShowError("两次输入的新主密码不一致。");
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
