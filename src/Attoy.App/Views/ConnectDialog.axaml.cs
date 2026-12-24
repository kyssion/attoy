using Avalonia.Controls;
using Avalonia.Interactivity;
using Attoy.Core.Hosts;
using Attoy.Core.Security;

namespace Attoy.App.Views;

public sealed record SshDialogCredentials(
    string? Password,
    string? IdentityFile,
    string? Passphrase,
    bool UseAgent,
    bool SaveToVault,
    string? KeychainEntryId = null,
    string? OtpSecret = null);

public sealed record KeychainChoice(string? Id, string Name);

public partial class ConnectDialog : Window
{
    private readonly Host _host;
    private readonly bool _vaultAvailable;

    public ConnectDialog() : this(new Host { Label = "主机", Address = "127.0.0.1", User = "user" }, null, false) { }

    public ConnectDialog(Host host, HostCredentialSecret? saved, bool vaultAvailable, IReadOnlyList<KeychainEntry>? keychain = null)
    {
        _host = host;
        _vaultAvailable = vaultAvailable;
        InitializeComponent();
        HeaderText.Text = $"连接到 {host.Label}";
        SubText.Text = $"{host.User}@{host.Address}:{host.Port} · {host.Protocol.ToString().ToUpperInvariant()}";
        IdentityBox.Text = host.IdentityFile ?? string.Empty;
        PasswordBox.Text = saved?.Password ?? string.Empty;
        PassphraseBox.Text = saved?.Passphrase ?? string.Empty;
        OtpBox.Text = saved?.OtpSecret ?? string.Empty;
        AgentCheck.IsChecked = host.AuthMethod is HostAuthMethod.Agent or HostAuthMethod.Auto;
        SaveCheck.IsChecked = false;
        SaveCheck.IsEnabled = vaultAvailable;
        VaultHintText.Text = vaultAvailable
            ? "凭据仅用于本次连接；勾选保存后将加密写入本机保险库（AES-256-GCM，密钥保存在系统凭据存储）。"
            : "保险库当前不可用或已锁定；本次填写的凭据不会保存。";
        if (vaultAvailable && keychain is { Count: > 0 })
        {
            var choices = new List<KeychainChoice> { new(null, "不使用密钥链") };
            choices.AddRange(keychain.Select(entry => new KeychainChoice(entry.Id, $"{entry.Name}（{entry.KeyType}）")));
            KeychainCombo.ItemsSource = choices;
            KeychainCombo.SelectedIndex = 0;
            KeychainPanel.IsVisible = true;
        }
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
        var otp = OtpBox.Text?.Trim() ?? string.Empty;
        var useAgent = AgentCheck.IsChecked == true;
        var keychain = KeychainPanel.IsVisible ? KeychainCombo.SelectedItem as KeychainChoice : null;
        var keychainId = keychain?.Id;
        var save = SaveCheck.IsChecked == true && _vaultAvailable;
        if (password.Length == 0 && identity.Length == 0 && !useAgent && string.IsNullOrEmpty(keychainId))
        {
            ShowError("请填写密码、私钥文件、选择密钥链密钥，或勾选使用 SSH agent 中的至少一种认证方式。");
            return;
        }
        if (identity.Length > 0 && !File.Exists(identity))
        {
            ShowError("私钥文件不存在：" + identity);
            return;
        }
        if (otp.Length > 0)
        {
            try
            {
                var generated = otp.StartsWith("otpauth://", StringComparison.OrdinalIgnoreCase)
                    ? OtpGenerator.ComputeTotp(OtpGenerator.ParseUri(otp), DateTimeOffset.UtcNow)
                    : OtpGenerator.ComputeTotp(new OtpSecret { Base32Secret = otp }, DateTimeOffset.UtcNow);
                if (generated.Length is < 6 or > 8) throw new FormatException("OTP 位数无效");
            }
            catch (Exception ex) when (ex is FormatException or ArgumentException)
            {
                ShowError("OTP 密钥无效（需要 Base32 或 otpauth:// URI）：" + ex.Message);
                return;
            }
        }
        Close(new SshDialogCredentials(
            password.Length > 0 ? password : null,
            identity.Length > 0 ? identity : null,
            passphrase.Length > 0 ? passphrase : null,
            useAgent,
            save,
            keychainId,
            otp.Length > 0 ? otp : null));
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.IsVisible = true;
    }
}
