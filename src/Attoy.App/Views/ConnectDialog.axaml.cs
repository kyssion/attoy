using Avalonia.Controls;
using Avalonia.Interactivity;
using Attoy.Core.Hosts;

namespace Attoy.App.Views;

public sealed record SshDialogCredentials(string? Password, string? IdentityFile, string? Passphrase, bool UseAgent);

public partial class ConnectDialog : Window
{
    public ConnectDialog() : this(new Host { Label = "主机", Address = "127.0.0.1", User = "user" }) { }

    public ConnectDialog(Host host)
    {
        InitializeComponent();
        HeaderText.Text = $"连接到 {host.Label}";
        SubText.Text = $"{host.User}@{host.Address}:{host.Port} · {host.Protocol.ToString().ToUpperInvariant()}";
        IdentityBox.Text = host.IdentityFile ?? string.Empty;
        AgentCheck.IsChecked = host.AuthMethod is HostAuthMethod.Agent or HostAuthMethod.Auto;
        Opened += (_, _) =>
        {
            if (host.AuthMethod == HostAuthMethod.PrivateKey && !string.IsNullOrEmpty(IdentityBox.Text))
                PassphraseBox.Focus();
            else
                PasswordBox.Focus();
        };
    }

    private void OnConnect(object? sender, RoutedEventArgs e)
    {
        var password = PasswordBox.Text ?? string.Empty;
        var identity = IdentityBox.Text?.Trim() ?? string.Empty;
        var passphrase = PassphraseBox.Text ?? string.Empty;
        var useAgent = AgentCheck.IsChecked == true;
        if (password.Length == 0 && identity.Length == 0 && !useAgent)
        {
            ShowError("请填写密码、私钥文件，或勾选使用 SSH agent 中的至少一种认证方式。");
            return;
        }
        if (identity.Length > 0 && !File.Exists(identity))
        {
            ShowError("私钥文件不存在：" + identity);
            return;
        }
        Close(new SshDialogCredentials(
            password.Length > 0 ? password : null,
            identity.Length > 0 ? identity : null,
            passphrase.Length > 0 ? passphrase : null,
            useAgent));
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.IsVisible = true;
    }
}
