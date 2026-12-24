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
            KnownHostStatus.Changed => "主机密钥已变化",
            KnownHostStatus.Revoked => "主机密钥已被撤销",
            KnownHostStatus.Trusted => "主机密钥已信任",
            _ => "首次连接此主机",
        };
        StatusText.Text = prompt.Status switch
        {
            KnownHostStatus.Changed =>
                "警告：服务器出示的主机密钥与已保存的不同。服务器重装可能造成变化，也可能是中间人攻击。请先与服务端管理员核对新指纹。",
            KnownHostStatus.Revoked =>
                "该主机密钥已被标记为撤销（@revoked），不能信任。",
            KnownHostStatus.Trusted => "该主机密钥已在 known_hosts 中信任。",
            _ => "发送任何凭据之前，请核对下面的指纹与服务器上 ssh-keygen -lf 输出的指纹一致。",
        };
        HostText.Text = $"{prompt.Host}:{prompt.Port}";
        FingerprintText.Text = $"{prompt.KeyType}\n{prompt.Sha256Fingerprint}";
        if (prompt.PreviousFingerprint is not null)
        {
            PreviousText.Text = $"已保存的旧指纹：{prompt.PreviousFingerprint}";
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
