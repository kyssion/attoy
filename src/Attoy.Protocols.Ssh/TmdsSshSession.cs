using System.Net;
using System.Security.Cryptography;
using System.Text;
using Attoy.Core.I18n;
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

/// <summary>Wrapper around one remote exec process (used by the SCP client).</summary>
public sealed class SshExecProcess : IDisposable
{
    private readonly RemoteProcess _process;
    private readonly Stream _stdout;
    private readonly StringBuilder _stderr = new();
    private int _disposed;

    internal SshExecProcess(RemoteProcess process)
    {
        _process = process;
        var handler = new StderrHandler((data, state, _) =>
        {
            lock (_stderr) _stderr.Append(Encoding.UTF8.GetString(data.Span));
            return ValueTask.CompletedTask;
        }, null);
        _stdout = process.ReadAsStream(handler);
    }

    public Stream StandardInput => _process.StandardInputStream;
    public Stream StandardOutput => _stdout;
    public string StandardError { get { lock (_stderr) return _stderr.ToString(); } }

    public void WriteEof()
    {
        try { _process.WriteEof(); } catch (Exception) { }
    }

    public ValueTask<int> WaitForExitAsync(CancellationToken cancellationToken = default) =>
        _process.GetExitCodeAsync(cancellationToken);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try { _process.Dispose(); } catch (Exception) { }
    }
}

internal sealed class RelaySftpProgress : SftpProgressHandler
{
    private readonly Action<long> _onPosition;
    public RelaySftpProgress(Action<long> onPosition) => _onPosition = onPosition;
    protected override void DataTransferred(int index, long transferred, long position) => _onPosition(position);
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

    /// <summary>Uploads one file while reporting the remote position (bytes written).</summary>
    public ValueTask UploadFileAsync(string localPath, string remotePath, bool overwrite, Action<long>? progress, CancellationToken cancellationToken = default) =>
        _sftp.UploadFileAsync(localPath, remotePath, overwrite, null, progress is null ? null : new RelaySftpProgress(progress), cancellationToken);

    /// <summary>Downloads one file while reporting bytes received.</summary>
    public ValueTask DownloadFileAsync(string remotePath, string localPath, bool overwrite, Action<long>? progress, CancellationToken cancellationToken = default) =>
        _sftp.DownloadFileAsync(remotePath, localPath, overwrite, progress is null ? null : new RelaySftpProgress(progress), cancellationToken);

    public async Task<long> GetFileLengthAsync(string path, CancellationToken cancellationToken = default)
    {
        var file = await _sftp.OpenFileAsync(path, FileAccess.Read, new FileOpenOptions(), cancellationToken);
        if (file is null) return 0;
        await using (file)
            return await file.GetLengthAsync(cancellationToken);
    }

    public async Task<string?> HashPrefixAsync(string path, long count, CancellationToken cancellationToken = default)
    {
        SftpFile? file = null;
        try
        {
            file = await _sftp.OpenFileAsync(path, FileAccess.Read, new FileOpenOptions(), cancellationToken);
            if (file is null) return null;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[64 * 1024];
            long remaining = count;
            while (remaining > 0)
            {
                var toRead = (int)Math.Min(buffer.Length, remaining);
                var read = await file.ReadAsync(buffer.AsMemory(0, toRead), cancellationToken);
                if (read <= 0) return null;
                hash.AppendData(buffer, 0, read);
                remaining -= read;
            }
            return Convert.ToHexString(hash.GetHashAndReset());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException)
        {
            return null;
        }
        finally
        {
            if (file is not null) { try { await file.CloseAsync(CancellationToken.None); } catch (Exception) { } try { file.Dispose(); } catch (Exception) { } }
        }
    }

    public async Task UploadResumeAsync(string localPath, string remoteTempPath, long offset, Action<long>? progress, CancellationToken cancellationToken = default)
    {
        await using var local = new FileStream(localPath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true);
        if (offset > 0) local.Seek(offset, SeekOrigin.Begin);
        var remote = await _sftp.OpenOrCreateFileAsync(remoteTempPath, FileAccess.Write, new FileOpenOptions { CacheLength = true }, cancellationToken)
            ?? throw new IOException("cannot open remote temporary file: " + remoteTempPath);
        try
        {
            if (offset > 0) remote.Seek(offset, SeekOrigin.Begin);
            var buffer = new byte[64 * 1024];
            long position = offset;
            int read;
            while ((read = await local.ReadAsync(buffer, cancellationToken)) > 0)
            {
                await remote.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                position += read;
                progress?.Invoke(position);
            }
            await remote.FlushAsync(cancellationToken);
        }
        finally
        {
            try { await remote.CloseAsync(CancellationToken.None); } catch (Exception) { }
            remote.Dispose();
        }
    }

    public async Task DownloadResumeAsync(string remotePath, string localTempPath, long offset, Action<long>? progress, CancellationToken cancellationToken = default)
    {
        var directory = Path.GetDirectoryName(localTempPath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        await using var local = new FileStream(localTempPath, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, 65536, useAsync: true);
        local.SetLength(offset);
        local.Seek(offset, SeekOrigin.Begin);
        var remote = await _sftp.OpenFileAsync(remotePath, FileAccess.Read, new FileOpenOptions { CacheLength = true }, cancellationToken)
            ?? throw new FileNotFoundException("remote file not found: " + remotePath, remotePath);
        try
        {
            if (offset > 0) remote.Seek(offset, SeekOrigin.Begin);
            var buffer = new byte[64 * 1024];
            long position = offset;
            int read;
            while ((read = await remote.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken)) > 0)
            {
                await local.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                position += read;
                progress?.Invoke(position);
            }
            await local.FlushAsync(cancellationToken);
        }
        finally
        {
            try { await remote.CloseAsync(CancellationToken.None); } catch (Exception) { }
            remote.Dispose();
        }
    }

    public ValueTask DeleteFileAsync(string path, CancellationToken cancellationToken = default) =>
        _sftp.DeleteFileAsync(path, cancellationToken);

    public ValueTask DeleteDirectoryAsync(string path, bool recursive = false, CancellationToken cancellationToken = default) =>
        _sftp.DeleteDirectoryAsync(path, recursive, null, cancellationToken);

    public ValueTask RenameAsync(string oldPath, string newPath, CancellationToken cancellationToken = default) =>
        _sftp.RenameAsync(oldPath, newPath, cancellationToken);

    public async Task SetPermissionsAsync(string path, UnixFilePermissions permissions, CancellationToken cancellationToken = default)
    {
        await _sftp.SetAttributesAsync(path, permissions, null, null, null, [], cancellationToken);
    }

    public Task SetPermissionsAsync(string path, uint mode, CancellationToken cancellationToken = default) =>
        SetPermissionsAsync(path, (UnixFilePermissions)mode, cancellationToken);

    public async Task SetOwnerAsync(string path, int uid, int gid, CancellationToken cancellationToken = default)
    {
        await _sftp.SetAttributesAsync(path, null, null, null, (uid, gid), [], cancellationToken);
    }

    public async Task<DateTimeOffset?> GetLastWriteTimeAsync(string path, CancellationToken cancellationToken = default)
    {
        var attributes = await _sftp.GetAttributesAsync(path, true, [], cancellationToken);
        return attributes?.LastWriteTime;
    }

    public async Task SetLastWriteTimeAsync(string path, DateTimeOffset modifiedUtc, CancellationToken cancellationToken = default)
    {
        await _sftp.SetAttributesAsync(path, null, (modifiedUtc, modifiedUtc), null, null, [], cancellationToken);
    }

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

    internal SshForwardHandle(IDisposable forward, EndPoint? listenEndPoint = null, int boundPort = 0, ForwardStats? stats = null)
    {
        _forward = forward;
        ListenEndPoint = listenEndPoint;
        BoundPort = listenEndPoint is IPEndPoint ip ? ip.Port : boundPort;
        Stats = stats ?? new ForwardStats();
    }

    public EndPoint? ListenEndPoint { get; }

    public int BoundPort { get; }
    public ForwardStats Stats { get; }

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
    Task<SshExecProcess> OpenExecAsync(string command, CancellationToken cancellationToken = default);
    Task<SshForwardHandle> StartLocalForwardAsync(string bindHost, int bindPort, string remoteHost, int remotePort, CancellationToken cancellationToken = default);
    Task<SshForwardHandle> StartRemoteForwardAsync(string bindHost, int bindPort, string localHost, int localPort, CancellationToken cancellationToken = default);
    Task<SshForwardHandle> StartSocksForwardAsync(string bindHost, int bindPort, CancellationToken cancellationToken = default);
    Task<SshForwardHandle> StartHttpConnectForwardAsync(string bindHost, int bindPort, CancellationToken cancellationToken = default);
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

    private sealed class AsyncSessionDisposer : IDisposable
    {
        private readonly TmdsSshSession _session;
        public AsyncSessionDisposer(TmdsSshSession session) => _session = session;
        public void Dispose()
        {
            try { _session.DisposeAsync().AsTask().GetAwaiter().GetResult(); } catch (Exception) { }
        }
    }

    private static void DisposeChain(List<IDisposable> resources)
    {
        for (var i = resources.Count - 1; i >= 0; i--)
        {
            try { resources[i].Dispose(); } catch (Exception) { }
        }
        resources.Clear();
    }

    public async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_client is not null) throw new InvalidOperationException("session already connected");

        var credentials = BuildCredentials();
        if (credentials.Count == 0)
            throw new InvalidOperationException("no SSH credentials configured (provide password, private key, agent or prompt handler)");

        var chainResources = new List<IDisposable>();
        var targetHost = _options.ConnectHost ?? _options.Host;
        var targetPort = _options.ConnectPort ?? _options.Port;
        try
        {
            if (_options.JumpHops.Count > 0 && _options.ConnectHost is null && _options.ConnectPort is null)
            {
                var previousPort = 0;
                for (var i = 0; i < _options.JumpHops.Count; i++)
                {
                    var hop = _options.JumpHops[i];
                    Report(Localization.FormatCurrent("i18n.protocols.ssh.connecting_jump_hop", i + 1, _options.JumpHops.Count, hop.Host, hop.Port));
                    var hopOptions = hop.Copy(hop.StageReporter ?? _options.StageReporter);
                    if (previousPort > 0)
                    {
                        hopOptions.ConnectHost = "127.0.0.1";
                        hopOptions.ConnectPort = previousPort;
                    }
                    var hopSession = new TmdsSshSession(hopOptions);
                    chainResources.Add(new AsyncSessionDisposer(hopSession));
                    await hopSession.ConnectAsync(cancellationToken).ConfigureAwait(false);
                    var nextHost = i + 1 < _options.JumpHops.Count ? _options.JumpHops[i + 1].Host : _options.Host;
                    var nextPort = i + 1 < _options.JumpHops.Count ? _options.JumpHops[i + 1].Port : _options.Port;
                    var forward = await hopSession.StartLocalForwardAsync("127.0.0.1", 0, nextHost, nextPort, cancellationToken).ConfigureAwait(false);
                    chainResources.Add(forward);
                    previousPort = forward.BoundPort;
                }
                targetHost = "127.0.0.1";
                targetPort = previousPort;
            }
            else if (_options.OutboundProxy is { } proxy)
            {
                Report(Localization.FormatCurrent("i18n.protocols.ssh.connecting_via_proxy", proxy.Type, proxy.Host, proxy.Port));
                var bridge = ProxyTunnelBridge.Start(proxy, targetHost, targetPort);
                chainResources.Add(bridge);
                targetHost = "127.0.0.1";
                targetPort = bridge.BoundPort;
            }
            else if (!string.IsNullOrWhiteSpace(_options.ProxyCommand))
            {
                Report(Localization.TCurrent("i18n.protocols.ssh.starting_proxy_command"));
                var bridge = ProcessProxyBridge.Start(_options.ProxyCommand, _options.Host, _options.Port, _options.User);
                chainResources.Add(bridge);
                targetHost = "127.0.0.1";
                targetPort = bridge.BoundPort;
            }

            Report(Localization.FormatCurrent("i18n.protocols.ssh.connecting_host", _options.Host, _options.Port));
            var settings = new SshClientSettings
            {
                HostName = targetHost,
                Port = targetPort,
                UserName = _options.User,
                ConnectTimeout = _options.ConnectTimeout,
                KeepAliveInterval = _options.KeepAliveInterval,
                KeepAliveCountMax = _options.KeepAliveCountMax,
                AutoReconnect = _options.AutoReconnect,
                ForwardAgent = _options.ForwardAgent ? ForwardMode.Request : ForwardMode.Off,
                ForwardX11 = _options.ForwardX11 ? ForwardMode.Request : ForwardMode.Off,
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
                try { _knownHosts.Trust(_options.Host, _options.Port, trust.KeyType, trust.KeyData, "attoy"); }
                catch
                {
                    client.Dispose();
                    throw;
                }
            }
            _children.AddRange(chainResources);
            chainResources.Clear();
            _client = client;
            _connected = true;
            Report(Localization.TCurrent("i18n.protocols.ssh.auth_succeeded"));
        }
        catch (SshHostKeyRejectedException)
        {
            DisposeChain(chainResources);
            throw;
        }
        catch (OperationCanceledException)
        {
            DisposeChain(chainResources);
            throw;
        }
        catch (SshConnectionException)
        {
            DisposeChain(chainResources);
            throw;
        }
        catch (Exception ex)
        {
            DisposeChain(chainResources);
            throw new SshConnectionException($"SSH connection to {_options.Host}:{_options.Port} failed: {ex.Message}", ex);
        }
    }

    public async Task<SshShell> OpenShellAsync(SshShellRequest request, CancellationToken cancellationToken = default)
    {
        var client = RequireClient();
        Report(Localization.TCurrent("i18n.protocols.ssh.opening_shell"));
        RemoteProcess process;
        try
        {
            var options = new ExecuteOptions
            {
                AllocateTerminal = true,
                TerminalType = request.TerminalType,
                TerminalSize = new TerminalSize(request.Columns, request.Rows, request.WidthPixels, request.HeightPixels),
            };
            process = string.IsNullOrWhiteSpace(request.Command)
                ? await client.ExecuteShellAsync(options, cancellationToken)
                : await client.ExecuteAsync(request.Command, options, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new SshConnectionException("failed to open SSH shell: " + ex.Message, ex);
        }
        var shell = new SshShell(process);
        _children.Add(shell);
        Report(Localization.TCurrent("i18n.protocols.ssh.shell_ready"));
        return shell;
    }

    public async Task<SshSftpClient> OpenSftpAsync(CancellationToken cancellationToken = default)
    {
        var client = RequireClient();
        Report(Localization.TCurrent("i18n.protocols.ssh.opening_sftp"));
        var sftp = await client.OpenSftpClientAsync(cancellationToken);
        var wrapper = new SshSftpClient(sftp);
        _children.Add(wrapper);
        return wrapper;
    }

    public async Task<SshExecProcess> OpenExecAsync(string command, CancellationToken cancellationToken = default)
    {
        var client = RequireClient();
        try
        {
            var process = await client.ExecuteAsync(command, cancellationToken);
            var wrapper = new SshExecProcess(process);
            _children.Add(wrapper);
            return wrapper;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new SshConnectionException("failed to execute remote command: " + ex.Message, ex);
        }
    }

    private sealed class CompositeDisposable : IDisposable
    {
        private readonly IDisposable[] _items;
        public CompositeDisposable(params IDisposable[] items) => _items = items;
        public void Dispose()
        {
            foreach (var item in _items)
            {
                try { item.Dispose(); } catch (Exception) { }
            }
        }
    }

    public async Task<SshForwardHandle> StartLocalForwardAsync(string bindHost, int bindPort, string remoteHost, int remotePort, CancellationToken cancellationToken = default)
    {
        var client = RequireClient();
        var upstream = await client.StartForwardAsync(
            BindEndPoint("127.0.0.1", 0),
            new RemoteHostEndPoint(remoteHost, remotePort), cancellationToken);
        if (upstream.ListenEndPoint is not IPEndPoint upstreamEndPoint)
        {
            upstream.Dispose();
            throw new SshConnectionException("local forward upstream did not report a bound endpoint");
        }
        try
        {
            var relay = TcpStatsRelay.Start(BindEndPoint(bindHost, bindPort), "127.0.0.1", upstreamEndPoint.Port);
            var handle = new SshForwardHandle(new CompositeDisposable(relay, upstream), relay.ListenEndPoint, relay.BoundPort, relay.Stats);
            _children.Add(handle);
            return handle;
        }
        catch
        {
            upstream.Dispose();
            throw;
        }
    }

    public async Task<SshForwardHandle> StartRemoteForwardAsync(string bindHost, int bindPort, string localHost, int localPort, CancellationToken cancellationToken = default)
    {
        var client = RequireClient();
        var relay = TcpStatsRelay.Start(new IPEndPoint(IPAddress.Loopback, 0), localHost, localPort);
        try
        {
            var forward = await client.StartRemoteForwardAsync(
                new RemoteIPListenEndPoint(bindHost, bindPort),
                new IPEndPoint(IPAddress.Loopback, relay.BoundPort), cancellationToken);
            EndPoint? listen = null;
            var boundPort = bindPort;
            if (forward.ListenEndPoint is RemoteIPListenEndPoint remote)
            {
                boundPort = remote.Port;
                if (IPAddress.TryParse(remote.Address, out var address))
                    listen = new IPEndPoint(address, remote.Port);
            }
            var handle = new SshForwardHandle(new CompositeDisposable(forward, relay), listen, boundPort, relay.Stats);
            _children.Add(handle);
            return handle;
        }
        catch
        {
            relay.Dispose();
            throw;
        }
    }

    public async Task<SshForwardHandle> StartSocksForwardAsync(string bindHost, int bindPort, CancellationToken cancellationToken = default)
    {
        var client = RequireClient();
        var upstream = await client.StartSocksForwardAsync(BindEndPoint("127.0.0.1", 0), cancellationToken);
        if (upstream.ListenEndPoint is not IPEndPoint upstreamEndPoint)
        {
            upstream.Dispose();
            throw new SshConnectionException("SOCKS forward upstream did not report a bound endpoint");
        }
        try
        {
            var relay = TcpStatsRelay.Start(BindEndPoint(bindHost, bindPort), "127.0.0.1", upstreamEndPoint.Port);
            var handle = new SshForwardHandle(new CompositeDisposable(relay, upstream), relay.ListenEndPoint, relay.BoundPort, relay.Stats);
            _children.Add(handle);
            return handle;
        }
        catch
        {
            upstream.Dispose();
            throw;
        }
    }

    public Task<SshForwardHandle> StartHttpConnectForwardAsync(string bindHost, int bindPort, CancellationToken cancellationToken = default)
    {
        var client = RequireClient();
        var endpoint = BindEndPoint(bindHost, bindPort);
        var server = HttpConnectForward.Start(endpoint, async (host, port, token) =>
            await client.OpenTcpConnectionAsync(host, port, token));
        var handle = new SshForwardHandle(server, server.ListenEndPoint,
            server.ListenEndPoint is IPEndPoint ip ? ip.Port : 0, server.Stats);
        _children.Add(handle);
        return Task.FromResult(handle);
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
        PrivateKeyCredential? keyCredential = null;
        string? keyPathForCert = null;
        if (!string.IsNullOrEmpty(_options.PrivateKeyData))
        {
            var keyText = _options.PrivateKeyData;
            if (PpkKeyConverter.LooksLikePpk(keyText))
            {
                try { keyText = PpkKeyConverter.ConvertToOpenSshOrPem(keyText, _options.PrivateKeyPassphrase); }
                catch (PpkException ex) { throw new SshConnectionException(Localization.FormatCurrent("i18n.protocols.ssh.ppk_parse_failed", ex.Message), ex); }
            }
            keyCredential = new PrivateKeyCredential(keyText.ToCharArray(), _options.PrivateKeyPassphrase ?? string.Empty, "attoy-keychain");
        }
        else if (!string.IsNullOrEmpty(_options.PrivateKeyPath))
        {
            if (_options.PrivateKeyPath.EndsWith(".ppk", StringComparison.OrdinalIgnoreCase))
            {
                string ppkText;
                try { ppkText = File.ReadAllText(_options.PrivateKeyPath); }
                catch (Exception ex) { throw new SshConnectionException(Localization.FormatCurrent("i18n.protocols.ssh.ppk_read_failed", ex.Message), ex); }
                string converted;
                try { converted = PpkKeyConverter.ConvertToOpenSshOrPem(ppkText, _options.PrivateKeyPassphrase); }
                catch (PpkException ex) { throw new SshConnectionException(Localization.FormatCurrent("i18n.protocols.ssh.ppk_parse_failed", ex.Message), ex); }
                keyCredential = new PrivateKeyCredential(converted.ToCharArray(), string.Empty, "attoy-ppk");
            }
            else
            {
                keyCredential = new PrivateKeyCredential(_options.PrivateKeyPath, _options.PrivateKeyPassphrase ?? string.Empty, "attoy");
                keyPathForCert = _options.PrivateKeyPath;
            }
        }
        else if (!_options.IdentitiesOnly)
        {
            // Auto mode: try the usual OpenSSH default keys unless IdentitiesOnly is set.
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            foreach (var name in new[] { "id_ed25519", "id_ecdsa", "id_rsa" })
            {
                var path = Path.Combine(home, ".ssh", name);
                if (!File.Exists(path)) continue;
                var defaultKey = new PrivateKeyCredential(path, string.Empty, "attoy-default");
                var cert = path + "-cert.pub";
                if (File.Exists(cert)) list.Add(new CertificateCredential(cert, defaultKey));
                else list.Add(defaultKey);
            }
        }
        if (keyCredential is not null)
        {
            string? certPath = _options.CertificatePath ?? (keyPathForCert is not null && File.Exists(keyPathForCert + "-cert.pub") ? keyPathForCert + "-cert.pub" : null);
            if (string.IsNullOrEmpty(certPath) && !string.IsNullOrWhiteSpace(_options.CertificateData))
            {
                try
                {
                    var dir = Path.GetDirectoryName(_options.KnownHostsPath);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    var certDir = Path.Combine(string.IsNullOrEmpty(dir) ? Path.GetTempPath() : dir, "certificates");
                    Directory.CreateDirectory(certDir);
                    var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(_options.CertificateData)))[..16];
                    certPath = Path.Combine(certDir, hash + "-cert.pub");
                    if (!File.Exists(certPath)) File.WriteAllText(certPath, _options.CertificateData);
                }
                catch (Exception) { }
            }
            if (!string.IsNullOrEmpty(certPath) && File.Exists(certPath))
                list.Add(new CertificateCredential(certPath, keyCredential));
            list.Add(keyCredential);
        }
        if (_options.UseAgent)
            list.Add(new SshAgentCredentials());
        if (_options.UseKerberos)
            list.Add(new KerberosCredential(new System.Net.NetworkCredential(_options.User, _options.Password ?? string.Empty), false, null));
        if (_options.Password is not null)
            list.Add(new PasswordCredential(_options.Password));
        if (_options.AllowInteractivePrompts && (_options.PromptHandler is not null || _options.BatchPromptHandler is not null))
        {
            list.Add(new PasswordCredential(async (ctx, ct) =>
            {
                var answer = await AskAsync(new SshPrompt(_options.Host, _options.Port, _options.User, "Password:", true, ctx.Attempt), ct);
                return answer ?? throw new OperationCanceledException("authentication cancelled");
            }));
            list.Add(new KeyboardInteractiveCredential(async (ctx, ct) =>
            {
                var prompts = new List<SshPrompt>(ctx.Prompts.Count);
                foreach (var prompt in ctx.Prompts)
                {
                    prompts.Add(new SshPrompt(_options.Host, _options.Port, _options.User, prompt.Text, prompt.IsSecret,
                        ctx.Attempt, ctx.Instruction, ctx.Title));
                }
                IReadOnlyList<string>? result;
                if (_options.BatchPromptHandler is not null)
                {
                    result = await _options.BatchPromptHandler(_options.Host, _options.Port, _options.User, prompts, ctx.Attempt, ct);
                }
                else
                {
                    var answers = new List<string>(prompts.Count);
                    foreach (var prompt in prompts)
                    {
                        var answer = await AskAsync(prompt, ct);
                        if (answer is null) throw new OperationCanceledException("authentication cancelled");
                        answers.Add(answer);
                    }
                    result = answers;
                }
                return result ?? throw new OperationCanceledException("authentication cancelled");
            }));
        }
        return list;
    }

    private void Report(string stage) => _options.StageReporter?.Invoke(stage);

    private async ValueTask<string?> AskAsync(SshPrompt prompt, CancellationToken cancellationToken)
    {
        Report(Localization.TCurrent("i18n.protocols.ssh.waiting_auth_input"));
        if (_options.PromptHandler is not null)
            return await _options.PromptHandler(prompt, cancellationToken);
        if (_options.BatchPromptHandler is not null)
        {
            var result = await _options.BatchPromptHandler(_options.Host, _options.Port, _options.User,
                [prompt], prompt.Attempt, cancellationToken);
            return result is { Count: > 0 } ? result[0] : null;
        }
        return null;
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

        Report(Localization.FormatCurrent("i18n.protocols.ssh.waiting_host_key_confirm", prompt.Host, prompt.Port));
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
        Report(Localization.TCurrent("i18n.protocols.ssh.host_key_confirmed"));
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
