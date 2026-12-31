using Attoy.App.Services;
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

    public ConnectDialog() : this(new Host { Label = Localization.TCurrent("i18n.view.connect_default_host_label"), Address = "127.0.0.1", User = "user" }, null, false) { }

    public ConnectDialog(Host host, HostCredentialSecret? saved, bool vaultAvailable, IReadOnlyList<KeychainEntry>? keychain = null)
    {
        _host = host;
        _vaultAvailable = vaultAvailable;
        InitializeComponent();
        HeaderText.Text = Localization.FormatCurrent("i18n.view.connect_header_format", host.Label);
        SubText.Text = $"{host.User}@{host.Address}:{host.Port} · {host.Protocol.ToString().ToUpperInvariant()}";
        IdentityBox.Text = host.IdentityFile ?? string.Empty;
        PasswordBox.Text = saved?.Password ?? string.Empty;
        PassphraseBox.Text = saved?.Passphrase ?? string.Empty;
        OtpBox.Text = saved?.OtpSecret ?? string.Empty;
        AgentCheck.IsChecked = host.AuthMethod is HostAuthMethod.Agent or HostAuthMethod.Auto;
        SaveCheck.IsChecked = false;
        SaveCheck.IsEnabled = vaultAvailable;
        VaultHintText.Text = vaultAvailable
            ? Localization.TCurrent("i18n.view.connect_vault_hint_available")
            : Localization.TCurrent("i18n.view.connect_vault_hint_unavailable");
        if (vaultAvailable && keychain is { Count: > 0 })
        {
            var choices = new List<KeychainChoice> { new(null, Localization.TCurrent("i18n.view.connect_keychain_none")) };
            choices.AddRange(keychain.Select(entry => new KeychainChoice(entry.Id, Localization.FormatCurrent("i18n.view.connect_keychain_display_format", entry.Name, entry.KeyType))));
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
            ShowError(Localization.TCurrent("i18n.view.connect_auth_method_required"));
            return;
        }
        if (identity.Length > 0 && !File.Exists(identity))
        {
            ShowError(Localization.FormatCurrent("i18n.view.connect_identity_file_missing_format", identity));
            return;
        }
        if (otp.Length > 0)
        {
            try
            {
                var generated = otp.StartsWith("otpauth://", StringComparison.OrdinalIgnoreCase)
                    ? OtpGenerator.ComputeTotp(OtpGenerator.ParseUri(otp), DateTimeOffset.UtcNow)
                    : OtpGenerator.ComputeTotp(new OtpSecret { Base32Secret = otp }, DateTimeOffset.UtcNow);
                if (generated.Length is < 6 or > 8) throw new FormatException(Localization.TCurrent("i18n.view.connect_otp_digits_invalid"));
            }
            catch (Exception ex) when (ex is FormatException or ArgumentException)
            {
                ShowError(Localization.FormatCurrent("i18n.view.connect_otp_secret_invalid_format", ex.Message));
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
