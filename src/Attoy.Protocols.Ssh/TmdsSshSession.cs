using System.Net;
using Attoy.Core.Platform;
using Tmds.Ssh;
using TmdsClient = Tmds.Ssh.SshClient;
using TmdsSftp = Tmds.Ssh.SftpClient;

namespace Attoy.Protocols.Ssh;

/// <summary>Wrapper around one remote interactive shell (PTY) process.</summary>
public sealed class SshShell : IAsyncDisposable, IDisposable
{
    private readonly RemoteProcess _process;
    private readonly Stream _readStream;
    private int _disposed;

    internal SshShell(RemoteProcess process)
    {
        _process = process;
        _readStream = process.ReadAsStream(StderrHandler.Ignore);
    }

    public Stream ReadStream => _readStream;

    public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default) =>
        _process.WriteAsync(data, cancellationToken);

    public ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
        _readStream.ReadAsync(buffer, cancellationToken);

    public bool Resize(int columns, int rows, int widthPixels = 0, int heightPixels = 0) =>
        _process.SetTerminalSize(new TerminalSize(columns, rows, widthPixels, heightPixels));

    public bool SendSignal(string signalName) => _process.SendSignal(signalName);

    public ValueTask<int> WaitForExitAsync(CancellationToken cancellationToken = default) =>
        _process.GetExitCodeAsync(cancellationToken);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try { _readStream.Dispose(); } catch (IOException) { }
        _process.Dispose();
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}

/// <summary>Minimal SFTP client surface exposed by the SSH adapter.</summary>
public sealed class SshSftpClient : IDisposable
{
    private readonly TmdsSftp _sftp;
    private int _disposed;

    internal SshSftpClient(TmdsSftp sftp) => _sftp = sftp;

    public async Task<IReadOnlyList<SshFileEntry>> ListAsync(string path, CancellationToken cancellationToken = default)
    {
        var result = new List<SshFileEntry>();
        await foreach (var entry in _sftp.GetDirectory(path).GetDirectoryEntriesAsync(""))
        {
            cancellationToken.ThrowIfCancellationRequested();
            result.Add(new SshFileEntry(
                entry.Path,
                entry.Attributes.Length,
                entry.Attributes.FileType.ToString(),
                entry.Attributes.Permissions.ToString()));
        }
        return result;
    }

    public async Task<byte[]> ReadAllBytesAsync(string path, CancellationToken cancellationToken = default)
    {
        var file = await _sftp.OpenFileAsync(path, FileAccess.Read, new FileOpenOptions(), cancellationToken);
        if (file is null) throw new FileNotFoundException($"remote file not found: {path}", path);
        await using (file)
        {
            using var ms = new MemoryStream();
            await file.CopyToAsync(ms, cancellationToken);
            return ms.ToArray();
        }
    }

    public async Task WriteAllBytesAsync(string path, ReadOnlyMemory<byte> bytes, bool overwrite = false, CancellationToken cancellationToken = default)
    {
        using var ms = new MemoryStream(bytes.ToArray(), writable: false);
        await _sftp.UploadFileAsync(ms, path, overwrite,
            UnixFilePermissions.UserRead | UnixFilePermissions.UserWrite, null, cancellationToken);
    }

    public ValueTask UploadFileAsync(string localPath, string remotePath, bool overwrite = false, CancellationToken cancellationToken = default) =>
        _sftp.UploadFileAsync(localPath, remotePath, overwrite, null, null, cancellationToken);

    public ValueTask DownloadFileAsync(string remotePath, string localPath, bool overwrite = false, CancellationToken cancellationToken = default) =>
        _sftp.DownloadFileAsync(remotePath, localPath, overwrite, null, cancellationToken);

    public ValueTask DeleteFileAsync(string path, CancellationToken cancellationToken = default) =>
        _sftp.DeleteFileAsync(path, cancellationToken);

    public ValueTask DeleteDirectoryAsync(string path, bool recursive = false, CancellationToken cancellationToken = default) =>
        _sftp.DeleteDirectoryAsync(path, recursive, null, cancellationToken);

    public ValueTask RenameAsync(string oldPath, string newPath, CancellationToken cancellationToken = default) =>
        _sftp.RenameAsync(oldPath, newPath, cancellationToken);

    public ValueTask CreateDirectoryAsync(string path, bool createParents = false, CancellationToken cancellationToken = default) =>
        _sftp.CreateDirectoryAsync(path, createParents, cancellationToken: cancellationToken);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _sftp.Dispose();
    }
}

/// <summary>Handle for a local, remote or SOCKS port forward held by an SSH session.</summary>
public sealed class SshForwardHandle : IDisposable
{
    private readonly IDisposable _forward;
    private int _disposed;

    internal SshForwardHandle(IDisposable forward, EndPoint? listenEndPoint = null, int boundPort = 0)
    {
        _forward = forward;
        ListenEndPoint = listenEndPoint;
        BoundPort = listenEndPoint is IPEndPoint ip ? ip.Port : boundPort;
    }

    public EndPoint? ListenEndPoint { get; }

    public int BoundPort { get; }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _forward.Dispose();
    }
}

public interface ISshSession : IAsyncDisposable
{
    bool IsConnected { get; }
    Task ConnectAsync(CancellationToken cancellationToken = default);
    Task<SshShell> OpenShellAsync(SshShellRequest request, CancellationToken cancellationToken = default);
    Task<SshSftpClient> OpenSftpAsync(CancellationToken cancellationToken = default);
    Task<SshForwardHandle> StartLocalForwardAsync(string bindHost, int bindPort, string remoteHost, int remotePort, CancellationToken cancellationToken = default);
    Task<SshForwardHandle> StartRemoteForwardAsync(string bindHost, int bindPort, string localHost, int localPort, CancellationToken cancellationToken = default);
    Task<SshForwardHandle> StartSocksForwardAsync(string bindHost, int bindPort, CancellationToken cancellationToken = default);
}

/// <summary>
/// SSH session backed by Tmds.Ssh. Exposes a stable Attoy surface so the underlying
/// library can be upgraded or swapped without touching feature code.
/// </summary>
public sealed class TmdsSshSession : ISshSession
{
    private readonly SshConnectOptions _options;
    private readonly KnownHostsStore _knownHosts;
    private readonly List<IDisposable> _children = [];
    private TmdsClient? _client;
    private bool _connected;
    private bool _disposed;
    private SshHostKeyPrompt? _rejected;
    private (string KeyType, string KeyData)? _pendingTrust;

    public TmdsSshSession(SshConnectOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        if (string.IsNullOrWhiteSpace(options.Host)) throw new ArgumentException("host is required", nameof(options));
        if (options.Port is < 1 or > 65535) throw new ArgumentException("port must be 1..65535", nameof(options));
        if (string.IsNullOrWhiteSpace(options.User)) throw new ArgumentException("user is required", nameof(options));
        var knownHostsPath = options.KnownHostsPath;
        if (string.IsNullOrEmpty(knownHostsPath))
        {
            var dir = DataDirectory.EffectiveDirectory(DataDirectory.Current());
            knownHostsPath = Path.Combine(dir, "known_hosts");
        }
        _knownHosts = new KnownHostsStore(knownHostsPath);
    }

    public KnownHostsStore KnownHosts => _knownHosts;
    public bool IsConnected => _connected && _client is not null && !_disposed;

    public async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_client is not null) throw new InvalidOperationException("session already connected");

        var credentials = BuildCredentials();
        if (credentials.Count == 0)
            throw new InvalidOperationException("no SSH credentials configured (provide password, private key, agent or prompt handler)");

        var settings = new SshClientSettings
        {
            HostName = _options.Host,
            Port = _options.Port,
            UserName = _options.User,
            ConnectTimeout = _options.ConnectTimeout,
            KeepAliveInterval = _options.KeepAliveInterval,
            KeepAliveCountMax = _options.KeepAliveCountMax,
            AutoReconnect = _options.AutoReconnect,
            UserKnownHostsFilePaths = [_knownHosts.Path],
            GlobalKnownHostsFilePaths = [],
            UpdateKnownHostsFileAfterAuthentication = false,
        };
        settings.Credentials = credentials;
        if (_options.Environment is not null)
            settings.EnvironmentVariables = new Dictionary<string, string>(_options.Environment, StringComparer.Ordinal);
        settings.HostAuthentication = VerifyHostKeyAsync;

        var client = new TmdsClient(settings);
        _rejected = null;
        _pendingTrust = null;
        try
        {
            await client.ConnectAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            client.Dispose();
            if (_rejected is { } rejected)
                throw new SshHostKeyRejectedException(rejected);
            if (ex is OperationCanceledException) throw;
            throw new SshConnectionException($"SSH connection to {_options.Host}:{_options.Port} failed: {ex.Message}", ex);
        }

        if (_pendingTrust is { } trust)
        {
            try
            {
                _knownHosts.Trust(_options.Host, _options.Port, trust.KeyType, trust.KeyData, "attoy");
            }
            catch
            {
                client.Dispose();
                throw;
            }
        }
        _client = client;
        _connected = true;
    }

    public async Task<SshShell> OpenShellAsync(SshShellRequest request, CancellationToken cancellationToken = default)
    {
        var client = RequireClient();
        RemoteProcess process;
        try
        {
            process = await client.ExecuteShellAsync(new ExecuteOptions
            {
                AllocateTerminal = true,
                TerminalType = request.TerminalType,
                TerminalSize = new TerminalSize(request.Columns, request.Rows, request.WidthPixels, request.HeightPixels),
            }, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new SshConnectionException("failed to open SSH shell: " + ex.Message, ex);
        }
        var shell = new SshShell(process);
        _children.Add(shell);
        return shell;
    }

    public async Task<SshSftpClient> OpenSftpAsync(CancellationToken cancellationToken = default)
    {
        var client = RequireClient();
        var sftp = await client.OpenSftpClientAsync(cancellationToken);
        var wrapper = new SshSftpClient(sftp);
        _children.Add(wrapper);
        return wrapper;
    }

    public async Task<SshForwardHandle> StartLocalForwardAsync(string bindHost, int bindPort, string remoteHost, int remotePort, CancellationToken cancellationToken = default)
    {
        var client = RequireClient();
        var forward = await client.StartForwardAsync(
            BindEndPoint(bindHost, bindPort),
            new RemoteHostEndPoint(remoteHost, remotePort), cancellationToken);
        var handle = new SshForwardHandle(forward, forward.ListenEndPoint);
        _children.Add(handle);
        return handle;
    }

    public async Task<SshForwardHandle> StartRemoteForwardAsync(string bindHost, int bindPort, string localHost, int localPort, CancellationToken cancellationToken = default)
    {
        var client = RequireClient();
        var forward = await client.StartRemoteForwardAsync(
            new RemoteIPListenEndPoint(bindHost, bindPort),
            new IPEndPoint(ParseIP(localHost), localPort), cancellationToken);
        EndPoint? listen = null;
        var boundPort = bindPort;
        if (forward.ListenEndPoint is RemoteIPListenEndPoint remote)
        {
            boundPort = remote.Port;
            if (IPAddress.TryParse(remote.Address, out var address))
                listen = new IPEndPoint(address, remote.Port);
        }
        var handle = new SshForwardHandle(forward, listen, boundPort);
        _children.Add(handle);
        return handle;
    }

    public async Task<SshForwardHandle> StartSocksForwardAsync(string bindHost, int bindPort, CancellationToken cancellationToken = default)
    {
        var client = RequireClient();
        var forward = await client.StartSocksForwardAsync(BindEndPoint(bindHost, bindPort), cancellationToken);
        var handle = new SshForwardHandle(forward, forward.ListenEndPoint);
        _children.Add(handle);
        return handle;
    }

    private TmdsClient RequireClient() =>
        IsConnected && _client is not null ? _client : throw new InvalidOperationException("SSH session is not connected");

    private static IPEndPoint BindEndPoint(string host, int port) => new(ParseIP(host), port);

    private static IPAddress ParseIP(string host) =>
        string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) ? IPAddress.Loopback
        : IPAddress.TryParse(host, out var ip) ? ip
        : throw new ArgumentException($"bind address must be an IP address or localhost: {host}");

    private List<Credential> BuildCredentials()
    {
        var list = new List<Credential>();
        if (!string.IsNullOrEmpty(_options.PrivateKeyPath))
            list.Add(new PrivateKeyCredential(_options.PrivateKeyPath, _options.PrivateKeyPassphrase ?? string.Empty, "attoy"));
        if (_options.UseAgent)
            list.Add(new SshAgentCredentials());
        if (_options.Password is not null)
            list.Add(new PasswordCredential(_options.Password));
        if (_options.AllowInteractivePrompts && _options.PromptHandler is not null)
        {
            list.Add(new PasswordCredential(async (ctx, ct) =>
            {
                var answer = await AskAsync(new SshPrompt(_options.Host, _options.Port, _options.User, "Password:", true, ctx.Attempt), ct);
                return answer ?? throw new OperationCanceledException("authentication cancelled");
            }));
            list.Add(new KeyboardInteractiveCredential(async (ctx, ct) =>
            {
                var answers = new List<string>(ctx.Prompts.Count);
                foreach (var prompt in ctx.Prompts)
                {
                    var item = new SshPrompt(_options.Host, _options.Port, _options.User, prompt.Text, prompt.IsSecret,
                        ctx.Attempt, ctx.Instruction, ctx.Title);
                    var answer = await AskAsync(item, ct);
                    if (answer is null) throw new OperationCanceledException("authentication cancelled");
                    answers.Add(answer);
                }
                IReadOnlyList<string>? result = answers;
                return result;
            }));
        }
        return list;
    }

    private async ValueTask<string?> AskAsync(SshPrompt prompt, CancellationToken cancellationToken)
    {
        if (_options.PromptHandler is null) return null;
        return await _options.PromptHandler(prompt, cancellationToken);
    }

    private async ValueTask<bool> VerifyHostKeyAsync(HostAuthenticationContext ctx, CancellationToken cancellationToken)
    {
        var publicKey = ctx.ConnectionInfo.ServerKey.Key;
        var (keyType, keyData) = ParsePublicKey(publicKey);
        var match = _knownHosts.Lookup(_options.Host, _options.Port, keyType, keyData);
        var status = match.Status;
        if (status == KnownHostStatus.Unknown)
        {
            status = ctx.KnownHostResult switch
            {
                KnownHostResult.Changed => KnownHostStatus.Changed,
                KnownHostResult.Revoked => KnownHostStatus.Revoked,
                KnownHostResult.Trusted => KnownHostStatus.Trusted,
                _ => KnownHostStatus.Unknown,
            };
        }
        var fingerprint = publicKey.SHA256FingerPrint.StartsWith("SHA256:", StringComparison.OrdinalIgnoreCase)
            ? publicKey.SHA256FingerPrint
            : "SHA256:" + publicKey.SHA256FingerPrint;
        var prompt = new SshHostKeyPrompt(
            _options.Host, _options.Port, keyType, keyData, fingerprint,
            status, match.KeyType, match.Fingerprint);
        if (status == KnownHostStatus.Trusted) return true;

        SshHostKeyDecision decision;
        if (_options.HostKeyVerifier is null)
        {
            decision = SshHostKeyDecision.Reject;
        }
        else
        {
            decision = await _options.HostKeyVerifier(prompt, cancellationToken);
        }
        if (decision == SshHostKeyDecision.Reject)
        {
            _rejected = prompt;
            return false;
        }
        if (decision == SshHostKeyDecision.TrustAndSave)
            _pendingTrust = (keyType, keyData);
        return true;
    }

    private static (string KeyType, string KeyData) ParsePublicKey(PublicKey key)
    {
        var text = key.ToString().Trim();
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 2) return (parts[0], parts[1]);
        return (key.Type, text);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        _connected = false;
        foreach (var child in _children)
        {
            try { child.Dispose(); } catch (Exception) { }
        }
        _children.Clear();
        if (_client is not null)
        {
            try { _client.Dispose(); } catch (Exception) { }
            _client = null;
        }
    }
}
