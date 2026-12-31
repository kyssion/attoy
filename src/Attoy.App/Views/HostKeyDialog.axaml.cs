using Attoy.App.Services;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Attoy.Protocols.Ssh;

namespace Attoy.App.Views;

public partial class HostKeyDialog : Window
{
    public HostKeyDialog() : this(new SshHostKeyPrompt("host", 22, "ssh-ed25519", "", "SHA256:", KnownHostStatus.Unknown)) { }

    public HostKeyDialog(SshHostKeyPrompt prompt)
    {
        InitializeComponent();
        HeaderText.Text = prompt.Status switch
        {
            KnownHostStatus.Changed => Localization.TCurrent("i18n.view.host_key_header_changed"),
            KnownHostStatus.Revoked => Localization.TCurrent("i18n.view.host_key_header_revoked"),
            KnownHostStatus.Trusted => Localization.TCurrent("i18n.view.host_key_header_trusted"),
            _ => Localization.TCurrent("i18n.view.host_key_header_first_connection"),
        };
        StatusText.Text = prompt.Status switch
        {
            KnownHostStatus.Changed =>
                Localization.TCurrent("i18n.view.host_key_status_changed_warning"),
            KnownHostStatus.Revoked =>
                Localization.TCurrent("i18n.view.host_key_status_revoked"),
            KnownHostStatus.Trusted => Localization.TCurrent("i18n.view.host_key_status_trusted"),
            _ => Localization.TCurrent("i18n.view.host_key_status_first_connection"),
        };
        HostText.Text = $"{prompt.Host}:{prompt.Port}";
        FingerprintText.Text = $"{prompt.KeyType}\n{prompt.Sha256Fingerprint}";
        if (prompt.PreviousFingerprint is not null)
        {
            PreviousText.Text = Localization.FormatCurrent("i18n.view.host_key_previous_fingerprint_format", prompt.PreviousFingerprint);
            PreviousText.IsVisible = true;
        }
        if (prompt.Status == KnownHostStatus.Revoked)
        {
            SaveButton.IsEnabled = false;
            OnceButton.IsEnabled = false;
        }
        Opened += (_, _) => RejectButton.Focus();
    }

    private void OnReject(object? sender, RoutedEventArgs e) => Close(SshHostKeyDecision.Reject);
    private void OnTrustOnce(object? sender, RoutedEventArgs e) => Close(SshHostKeyDecision.TrustOnce);
    private void OnTrustAndSave(object? sender, RoutedEventArgs e) => Close(SshHostKeyDecision.TrustAndSave);
}
