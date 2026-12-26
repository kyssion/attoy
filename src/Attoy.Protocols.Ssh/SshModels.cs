namespace Attoy.Protocols.Ssh;

public enum KnownHostStatus
{
    Unknown,
    Trusted,
    Changed,
    Revoked,
}

public enum SshHostKeyDecision
{
    Reject,
    TrustOnce,
    TrustAndSave,
}

/// <summary>Information shown to the user before a host key is trusted or credentials are sent.</summary>
public sealed record SshHostKeyPrompt(
    string Host,
    int Port,
    string KeyType,
    string KeyData,
    string Sha256Fingerprint,
    KnownHostStatus Status,
    string? PreviousKeyType = null,
    string? PreviousFingerprint = null);

public delegate ValueTask<SshHostKeyDecision> SshHostKeyVerifier(SshHostKeyPrompt prompt, CancellationToken cancellationToken);

/// <summary>A question asked during password or keyboard-interactive authentication.</summary>
public sealed record SshPrompt(
    string Host,
    int Port,
    string User,
    string Prompt,
    bool IsSecret,
    int Attempt,
    string? Instruction = null,
    string? Title = null);

public delegate ValueTask<string?> SshPromptHandler(SshPrompt prompt, CancellationToken cancellationToken);

/// <summary>Asks all questions of one keyboard-interactive round in a single dialog.</summary>
public delegate ValueTask<IReadOnlyList<string>?> SshBatchPromptHandler(
    string host,
    int port,
    string user,
    IReadOnlyList<SshPrompt> prompts,
    int attempt,
    CancellationToken cancellationToken);

public sealed record SshShellRequest
{
    public int Columns { get; init; } = 80;
    public int Rows { get; init; } = 24;
    public int WidthPixels { get; init; } = 640;
    public int HeightPixels { get; init; } = 480;
    public string TerminalType { get; init; } = "xterm-256color";
    /// <summary>Optional command executed with a PTY (used by the private shell-integration wrapper).</summary>
    public string? Command { get; init; }
}

public sealed record SshFileEntry(string Path, long Length, string Type, string Permissions);

/// <summary>Connection options for one SSH session. Secrets are supplied per connection, not stored here.</summary>
public enum SshProxyType
{
    Socks5,
    HttpConnect,
}

/// <summary>Configuration for an outbound SOCKS5 or HTTP CONNECT proxy.</summary>
public sealed record SshOutboundProxy(SshProxyType Type, string Host, int Port, string? Username = null, string? Password = null);

public sealed class SshConnectOptions
{
    public required string Host { get; init; }
    public int Port { get; init; } = 22;
    public required string User { get; init; }

    /// <summary>Password credential. Mutually combinable with other explicit credentials for auto-auth order.</summary>
    public string? Password { get; init; }
    public string? PrivateKeyPath { get; init; }
    /// <summary>Raw OpenSSH/PEM private key text (used for keys stored in the vault keychain).</summary>
    public string? PrivateKeyData { get; init; }
    public string? PrivateKeyPassphrase { get; init; }
    public string? CertificatePath { get; init; }
    /// <summary>Inline OpenSSH user certificate text (materialized to a temporary file during authentication).</summary>
    public string? CertificateData { get; init; }
    public bool UseAgent { get; init; }
    public bool UseKerberos { get; init; }

    /// <summary>Used for single password prompts and keyboard-interactive rounds when no explicit credential succeeds (or alone).</summary>
    public SshPromptHandler? PromptHandler { get; init; }
    /// <summary>Optional combined prompt handler; keyboard-interactive rounds ask all questions in one dialog.</summary>
    public SshBatchPromptHandler? BatchPromptHandler { get; init; }
    /// <summary>When false, only explicit credentials are offered; when true (default) prompt credentials are appended.</summary>
    public bool AllowInteractivePrompts { get; init; } = true;

    /// <summary>OpenSSH-format known_hosts file. Defaults to known_hosts in the Attoy data directory.</summary>
    public string? KnownHostsPath { get; init; }

    /// <summary>
    /// Called for keys that are unknown, changed or revoked. When null, only previously trusted keys
    /// are accepted and unknown/changed keys are rejected.
    /// </summary>
    public SshHostKeyVerifier? HostKeyVerifier { get; init; }

    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(15);
    public TimeSpan KeepAliveInterval { get; init; } = TimeSpan.FromSeconds(30);
    public int KeepAliveCountMax { get; init; } = 3;
    public bool AutoReconnect { get; init; }
    public bool IdentitiesOnly { get; init; }
    public bool ForwardAgent { get; init; }
    public bool ForwardX11 { get; init; }
    /// <summary>Receives human-readable connection stages for status/diagnostics.</summary>
    public Action<string>? StageReporter { get; init; }
    public IReadOnlyDictionary<string, string>? Environment { get; init; }
    /// <summary>Ordered jump hosts (each connected and used as a direct-tcpip forward to the next hop).</summary>
    public IReadOnlyList<SshConnectOptions> JumpHops { get; init; } = [];
    /// <summary>Outbound SOCKS5/HTTP CONNECT proxy used when no jump chain is present.</summary>
    public SshOutboundProxy? OutboundProxy { get; init; }
    /// <summary>OpenSSH-style ProxyCommand whose stdio is bridged to the target.</summary>
    public string? ProxyCommand { get; init; }
    /// <summary>Internal endpoint override used when the TCP path is a local forward/ProxyCommand bridge.</summary>
    public string? ConnectHost { get; set; }
    public int? ConnectPort { get; set; }

    /// <summary>Copies all options while redirecting stage reports (used when duplicating a session).</summary>
    public SshConnectOptions Copy(Action<string>? stageReporter) => new()
    {
        Host = Host,
        Port = Port,
        User = User,
        Password = Password,
        PrivateKeyPath = PrivateKeyPath,
        PrivateKeyData = PrivateKeyData,
        PrivateKeyPassphrase = PrivateKeyPassphrase,
        CertificatePath = CertificatePath,
        CertificateData = CertificateData,
        UseAgent = UseAgent,
        UseKerberos = UseKerberos,
        PromptHandler = PromptHandler,
        BatchPromptHandler = BatchPromptHandler,
        AllowInteractivePrompts = AllowInteractivePrompts,
        KnownHostsPath = KnownHostsPath,
        HostKeyVerifier = HostKeyVerifier,
        ConnectTimeout = ConnectTimeout,
        KeepAliveInterval = KeepAliveInterval,
        KeepAliveCountMax = KeepAliveCountMax,
        AutoReconnect = AutoReconnect,
        IdentitiesOnly = IdentitiesOnly,
        ForwardAgent = ForwardAgent,
        ForwardX11 = ForwardX11,
        StageReporter = stageReporter,
        Environment = Environment,
        JumpHops = JumpHops,
        OutboundProxy = OutboundProxy,
        ProxyCommand = ProxyCommand,
        ConnectHost = ConnectHost,
        ConnectPort = ConnectPort,
    };

    public SshConnectOptions WithConnectEndpoint(string host, int port)
    {
        var copy = Copy(StageReporter);
        copy.ConnectHost = host;
        copy.ConnectPort = port;
        return copy;
    }
}

public sealed class SshHostKeyRejectedException : Exception
{
    public SshHostKeyRejectedException(SshHostKeyPrompt prompt)
        : base($"host key for {prompt.Host}:{prompt.Port} was rejected ({prompt.Status}, {prompt.Sha256Fingerprint})")
    {
        Prompt = prompt;
    }

    public SshHostKeyPrompt Prompt { get; }
}

public sealed class SshConnectionException : Exception
{
    public SshConnectionException(string message, Exception? inner = null) : base(message, inner) { }
}
