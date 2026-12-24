using Avalonia.Controls;
using Avalonia.Interactivity;
using Attoy.Core.Hosts;

namespace Attoy.App.Views;

public sealed record SshDialogCredentials(string? Password, string? IdentityFile, string? Passphrase, bool UseAgent, bool SaveToVault);

public partial class ConnectDialog : Window
{
    private readonly Host _host;
    private readonly bool _vaultAvailable;

    public ConnectDialog() : this(new Host { Label = "主机", Address = "127.0.0.1", User = "user" }, null, false) { }

    public ConnectDialog(Host host, HostCredentialSecret? saved, bool vaultAvailable)
    {
        _host = host;
        _vaultAvailable = vaultAvailable;
        InitializeComponent();
        HeaderText.Text = $"连接到 {host.Label}";
        SubText.Text = $"{host.User}@{host.Address}:{host.Port} · {host.Protocol.ToString().ToUpperInvariant()}";
        IdentityBox.Text = host.IdentityFile ?? string.Empty;
        PasswordBox.Text = saved?.Password ?? string.Empty;
        PassphraseBox.Text = saved?.Passphrase ?? string.Empty;
        AgentCheck.IsChecked = host.AuthMethod is HostAuthMethod.Agent or HostAuthMethod.Auto;
        SaveCheck.IsChecked = false;
        SaveCheck.IsEnabled = vaultAvailable;
        VaultHintText.Text = vaultAvailable
            ? "凭据仅用于本次连接；勾选保存后将加密写入本机保险库（AES-256-GCM，密钥保存在系统凭据存储）。"
            : "保险库当前不可用或已锁定；本次填写的凭据不会保存。";
        Opened += (_, _) =>
        {
            if (host.AuthMethod == HostAuthMethod.PrivateKey && !string.IsNullOrEmpty(IdentityBox.Text))
                PassphraseBox.Focus();
            else if (string.IsNullOrEmpty(PasswordBox.Text))
                PasswordBox.Focus();
            else
                PasswordBox.SelectAll();
        };
    }

    private void OnConnect(object? sender, RoutedEventArgs e)
    {
        var password = PasswordBox.Text ?? string.Empty;
        var identity = IdentityBox.Text?.Trim() ?? string.Empty;
        var passphrase = PassphraseBox.Text ?? string.Empty;
        var useAgent = AgentCheck.IsChecked == true;
        var save = SaveCheck.IsChecked == true && _vaultAvailable;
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
            useAgent,
            save));
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.IsVisible = true;
    }
}
