using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Attoy.App.Services;

namespace Attoy.App.Views;

public enum BackupPasswordMode
{
    Export,
    Import,
}

/// <summary>Password prompt for encrypted .attoybak export/import. Never logs or stores the password.</summary>
public sealed class BackupPasswordDialog : Window
{
    private readonly BackupPasswordMode _mode;
    private readonly TextBox _password;
    private readonly TextBox? _confirm;
    private readonly TextBlock _error;

    public BackupPasswordDialog(BackupPasswordMode mode)
    {
        _mode = mode;
        Title = mode == BackupPasswordMode.Export ? Localization.TCurrent("backup_password.export_title", "导出加密备份") : Localization.TCurrent("backup_password.import_title", "导入加密备份");
        Width = 460;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var root = new StackPanel { Margin = new Thickness(22), Spacing = 8 };
        root.Children.Add(new TextBlock
        {
            Text = mode == BackupPasswordMode.Export ? Localization.TCurrent("backup_password.set_header", "设置备份密码") : Localization.TCurrent("backup_password.input_header", "输入备份密码"),
            FontSize = 17,
            FontWeight = FontWeight.SemiBold,
        });
        root.Children.Add(new TextBlock
        {
            Text = mode == BackupPasswordMode.Export
                ? Localization.TCurrent("backup_password.export_help", "备份使用 AES-256-GCM + Argon2id 加密，密码至少 8 个字符；遗失后无法恢复。")
                : Localization.TCurrent("backup_password.import_help", "输入导出该 .attoybak 时设置的密码。"),
            FontSize = 12,
            Opacity = 0.7,
            TextWrapping = TextWrapping.Wrap,
        });
        _password = new TextBox { PasswordChar = '●', PlaceholderText = Localization.TCurrent("backup_password.placeholder", "备份密码") };
        root.Children.Add(_password);
        if (mode == BackupPasswordMode.Export)
        {
            _confirm = new TextBox { PasswordChar = '●', PlaceholderText = Localization.TCurrent("backup_password.confirm_placeholder", "再次输入备份密码") };
            root.Children.Add(_confirm);
        }
        _error = new TextBlock { Foreground = Brushes.IndianRed, FontSize = 12, TextWrapping = TextWrapping.Wrap };
        root.Children.Add(_error);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var cancel = new Button { Content = Localization.TCurrent("broadcast.cancel", "取消"), MinWidth = 76 };
        cancel.Click += (_, _) => Close(null);
        var ok = new Button { Content = mode == BackupPasswordMode.Export ? Localization.TCurrent("backup_password.export", "导出") : Localization.TCurrent("backup_password.import", "导入"), MinWidth = 84 };
        ok.Click += (_, _) => Submit();
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        root.Children.Add(buttons);
        Content = root;
        Opened += (_, _) => _password.Focus();
    }

    private void Submit()
    {
        var password = _password.Text ?? string.Empty;
        if (_mode == BackupPasswordMode.Export)
        {
            if (password.Length < 8)
            {
                _error.Text = Localization.TCurrent("backup_password.error_min", "备份密码至少需要 8 个字符。");
                return;
            }
            if (!string.Equals(password, _confirm?.Text ?? string.Empty, StringComparison.Ordinal))
            {
                _error.Text = Localization.TCurrent("backup_password.error_mismatch", "两次输入的备份密码不一致。");
                return;
            }
        }
        else if (password.Length == 0)
        {
            _error.Text = Localization.TCurrent("backup_password.error_required", "请输入备份密码。");
            return;
        }
        Close(password);
    }
}
