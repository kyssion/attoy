using Attoy.Core.Hosts;
using Attoy.Core.Settings;
using Attoy.Protocols.Ssh;

namespace Attoy.App.Services;

public sealed record SshConnectionCredentials(string? Password, string? IdentityFile, string? Passphrase, bool UseAgent, string? PrivateKeyData = null, bool UseKerberos = false, string? CertificateData = null);

/// <summary>
/// Maps a saved host record and global connection settings into the SSH adapter options.
/// Kept separate from the UI so the mapping is independently testable.
/// </summary>
public static class SshConnectionFactory
{
    public static SshConnectOptions Create(
        Host host,
        SshConnectionCredentials credentials,
        string dataDirectory,
        SettingsService? settings,
        SshHostKeyVerifier? hostKeyVerifier,
        SshPromptHandler? promptHandler,
        SshBatchPromptHandler? batchPromptHandler = null,
        Action<string>? stageReporter = null,
        SshOutboundProxy? outboundProxy = null,
        string? proxyCommand = null,
        IReadOnlyList<SshConnectOptions>? jumpHops = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (host.Protocol != HostProtocol.Ssh)
            throw new NotSupportedException($"protocol {host.Protocol} is not available yet; only SSH is supported");
        if (string.IsNullOrWhiteSpace(host.Address)) throw new ArgumentException("host address is required", nameof(host));
        if (string.IsNullOrWhiteSpace(host.User)) throw new ArgumentException("host user is required", nameof(host));

        var timeoutSeconds = ReadInt(settings, "connection_timeout_seconds", 15, 1, 300);
        var reconnectPolicy = ReadString(settings, "connection_reconnect", "on");
        var globalKeepAlive = ReadInt(settings, "connection_keepalive_seconds", 30, 0, 3600);
        var keepAliveSeconds = host.KeepAliveSeconds ?? globalKeepAlive;
        var keepAliveCountMax = host.KeepAliveCountMax ?? 3;

        return new SshConnectOptions
        {
            Host = host.Address,
            Port = host.Port,
            User = host.User,
            Password = credentials.Password,
            PrivateKeyPath = credentials.IdentityFile,
            PrivateKeyData = credentials.PrivateKeyData,
            CertificateData = credentials.CertificateData,
            PrivateKeyPassphrase = credentials.Passphrase,
            UseAgent = credentials.UseAgent,
            UseKerberos = credentials.UseKerberos || host.AuthMethod == HostAuthMethod.KerberosGssapi,
            PromptHandler = promptHandler,
            BatchPromptHandler = batchPromptHandler,
            KnownHostsPath = Path.Combine(dataDirectory, "known_hosts"),
            HostKeyVerifier = hostKeyVerifier,
            ConnectTimeout = TimeSpan.FromSeconds(timeoutSeconds),
            KeepAliveInterval = TimeSpan.FromSeconds(Math.Max(0, keepAliveSeconds)),
            KeepAliveCountMax = Math.Max(1, keepAliveCountMax),
            AutoReconnect = host.AutoReconnect || string.Equals(reconnectPolicy, "on", StringComparison.OrdinalIgnoreCase),
            IdentitiesOnly = host.IdentitiesOnly ?? false,
            ForwardAgent = host.AgentForwarding,
            ForwardX11 = host.X11Forwarding,
            StageReporter = stageReporter,
            Environment = host.Environment.Count > 0 ? new Dictionary<string, string>(host.Environment, StringComparer.Ordinal) : null,
            OutboundProxy = outboundProxy,
            ProxyCommand = proxyCommand ?? host.ProxyCommand,
            JumpHops = jumpHops ?? [],
        };
    }

    private static string ReadString(SettingsService? settings, string key, string fallback)
    {
        if (settings is null) return fallback;
        try { return settings.GetString(key); }
        catch (SettingException) { return fallback; }
    }

    private static int ReadInt(SettingsService? settings, string key, int fallback, int min, int max)
    {
        if (settings is null) return fallback;
        try
        {
            return Math.Clamp(settings.GetInt(key), min, max);
        }
        catch (SettingException)
        {
            return fallback;
        }
    }
}
