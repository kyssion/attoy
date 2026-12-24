using System.Net;
using System.Net.Sockets;
using System.Text;
using Attoy.Protocols.Ssh;

namespace Attoy.Tests.Ssh;

/// <summary>
/// Integration tests against Motty's e2esshd fixture. They run only when
/// ATTOY_SSH_IT_PORT / ATTOY_SSH_IT_IDENTITY / ATTOY_SSH_IT_ECHO_PORT are set
/// (see spikes/README.md); otherwise they are reported as inconclusive.
/// </summary>
[TestClass]
public sealed class TmdsSshSessionIntegrationTests
{
    private string _dir = null!;
    private string _knownHosts = null!;
    private int _port;
    private int _kbiPort;
    private int _echoPort;
    private string _identity = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-ssh-it-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _knownHosts = Path.Combine(_dir, "known_hosts");
        _port = int.TryParse(Environment.GetEnvironmentVariable("ATTOY_SSH_IT_PORT"), out var p) ? p : 0;
        _kbiPort = int.TryParse(Environment.GetEnvironmentVariable("ATTOY_SSH_IT_KBI_PORT"), out var k) ? k : 0;
        _echoPort = int.TryParse(Environment.GetEnvironmentVariable("ATTOY_SSH_IT_ECHO_PORT"), out var e) ? e : 0;
        _identity = Environment.GetEnvironmentVariable("ATTOY_SSH_IT_IDENTITY") ?? string.Empty;
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private void RequireFixture()
    {
        if (_port == 0 || _echoPort == 0 || _identity.Length == 0)
            Assert.Inconclusive("set ATTOY_SSH_IT_PORT, ATTOY_SSH_IT_ECHO_PORT and ATTOY_SSH_IT_IDENTITY to run e2esshd integration tests");
    }

    private SshConnectOptions PasswordOptions(SshHostKeyVerifier? verifier) => new()
    {
        Host = "127.0.0.1",
        Port = _port,
        User = "spike",
        Password = "secret",
        KnownHostsPath = _knownHosts,
        HostKeyVerifier = verifier,
    };

    private static async Task AssertShellMarkerAsync(ISshSession session)
    {
        await using var shell = await session.OpenShellAsync(new SshShellRequest { Columns = 80, Rows = 24 });
        await shell.WriteAsync(Encoding.UTF8.GetBytes("echo ATTOY_ADAPTER_$((40+2))\n"));
        var output = new StringBuilder();
        var buffer = new byte[4096];
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while (!output.ToString().Contains("ATTOY_ADAPTER_42"))
        {
            var n = await shell.ReadAsync(buffer, cts.Token);
            if (n <= 0) break;
            output.Append(Encoding.UTF8.GetString(buffer, 0, n));
        }
        StringAssert.Contains(output.ToString(), "ATTOY_ADAPTER_42");
        Assert.IsTrue(shell.Resize(100, 30, 800, 600));
        Assert.IsTrue(shell.SendSignal("WINCH"));
    }

    [TestMethod]
    public async Task Password_connect_prompts_unknown_key_saves_it_and_reconnects_without_prompt()
    {
        RequireFixture();
        SshHostKeyPrompt? seen = null;
        var verifier = new SshHostKeyVerifier((prompt, _) =>
        {
            seen = prompt;
            return ValueTask.FromResult(SshHostKeyDecision.TrustAndSave);
        });
        await using (var session = new TmdsSshSession(PasswordOptions(verifier)))
        {
            await session.ConnectAsync();
            Assert.IsTrue(session.IsConnected);
            await AssertShellMarkerAsync(session);
        }
        Assert.IsNotNull(seen);
        Assert.AreEqual(KnownHostStatus.Unknown, seen.Status);
        Assert.AreEqual("127.0.0.1", seen.Host);
        Assert.AreEqual(_port, seen.Port);
        StringAssert.StartsWith(seen.KeyType, "ssh-");
        StringAssert.StartsWith(seen.Sha256Fingerprint, "SHA256:");
        Assert.IsTrue(File.Exists(_knownHosts));
        var store = new KnownHostsStore(_knownHosts);
        Assert.AreEqual(KnownHostStatus.Trusted, store.Lookup("127.0.0.1", _port, seen.KeyType, seen.KeyData).Status);

        // Second connection with no verifier: the saved key must be accepted by both the store and Tmds.Ssh.
        var secondPrompts = 0;
        await using (var second = new TmdsSshSession(PasswordOptions((_, _) =>
        {
            secondPrompts++;
            return ValueTask.FromResult(SshHostKeyDecision.Reject);
        })))
        {
            await second.ConnectAsync();
            await AssertShellMarkerAsync(second);
        }
        Assert.AreEqual(0, secondPrompts);
    }

    [TestMethod]
    public async Task Trust_once_does_not_write_known_hosts_and_null_verifier_rejects_unknown_key()
    {
        RequireFixture();
        await using (var session = new TmdsSshSession(PasswordOptions((_, _) => ValueTask.FromResult(SshHostKeyDecision.TrustOnce))))
        {
            await session.ConnectAsync();
            await AssertShellMarkerAsync(session);
        }
        Assert.IsFalse(File.Exists(_knownHosts));

        await using var rejected = new TmdsSshSession(PasswordOptions(null));
        var ex = await Assert.ThrowsExactlyAsync<SshHostKeyRejectedException>(() => rejected.ConnectAsync());
        Assert.AreEqual(KnownHostStatus.Unknown, ex.Prompt.Status);
        Assert.IsFalse(rejected.IsConnected);
    }

    [TestMethod]
    public async Task Changed_host_key_prompts_with_old_fingerprint_and_save_replaces_it()
    {
        RequireFixture();
        var token = KnownHostsStore.HostToken("127.0.0.1", _port);
        var fakeKey = MakeFakeEd25519Key();
        File.WriteAllText(_knownHosts, $"{token} ssh-ed25519 {fakeKey}\n");
        var oldFingerprint = KnownHostsStore.Fingerprint(fakeKey);

        SshHostKeyPrompt? seen = null;
        await using (var session = new TmdsSshSession(PasswordOptions((prompt, _) =>
        {
            seen = prompt;
            return ValueTask.FromResult(SshHostKeyDecision.TrustAndSave);
        })))
        {
            await session.ConnectAsync();
            await AssertShellMarkerAsync(session);
        }
        Assert.IsNotNull(seen);
        Assert.AreEqual(KnownHostStatus.Changed, seen.Status);
        Assert.AreEqual(oldFingerprint, seen.PreviousFingerprint);
        Assert.AreNotEqual(oldFingerprint, seen.Sha256Fingerprint);
        var store = new KnownHostsStore(_knownHosts);
        Assert.AreEqual(KnownHostStatus.Trusted, store.Lookup("127.0.0.1", _port, seen.KeyType, seen.KeyData).Status);
        Assert.DoesNotContain(fakeKey, File.ReadAllText(_knownHosts));
    }

    [TestMethod]
    public async Task Private_key_connect_and_keyboard_interactive_connect()
    {
        RequireFixture();
        var keyOptions = new SshConnectOptions
        {
            Host = "127.0.0.1",
            Port = _port,
            User = "spike",
            PrivateKeyPath = _identity,
            PrivateKeyPassphrase = "key-secret",
            KnownHostsPath = _knownHosts,
            HostKeyVerifier = (_, _) => ValueTask.FromResult(SshHostKeyDecision.TrustAndSave),
        };
        await using (var session = new TmdsSshSession(keyOptions))
        {
            await session.ConnectAsync();
            await AssertShellMarkerAsync(session);
        }
        if (_kbiPort == 0)
        {
            Assert.Inconclusive("set ATTOY_SSH_IT_KBI_PORT to also exercise keyboard-interactive");
        }
        var kbiKnownHosts = Path.Combine(_dir, "known_hosts_kbi");
        var prompts = new List<SshPrompt>();
        var kbiOptions = new SshConnectOptions
        {
            Host = "127.0.0.1",
            Port = _kbiPort,
            User = "spike",
            KnownHostsPath = kbiKnownHosts,
            PromptHandler = (prompt, _) =>
            {
                prompts.Add(prompt);
                return ValueTask.FromResult<string?>(prompt.Prompt.Contains("Verification", StringComparison.OrdinalIgnoreCase) ? "123456" : "secret");
            },
            HostKeyVerifier = (_, _) => ValueTask.FromResult(SshHostKeyDecision.TrustAndSave),
        };
        await using var kbi = new TmdsSshSession(kbiOptions);
        await kbi.ConnectAsync();
        await AssertShellMarkerAsync(kbi);
        Assert.IsGreaterThanOrEqualTo(2, prompts.Count, "expected password + verification prompts");
        Assert.IsTrue(prompts.All(p => p.Port == _kbiPort && p.User == "spike"));
        Assert.IsTrue(prompts.Any(p => p.Prompt.Contains("Verification", StringComparison.OrdinalIgnoreCase)));
    }

    [TestMethod]
    public async Task Sftp_lists_reads_writes_and_deletes_over_the_adapter()
    {
        RequireFixture();
        await using var session = new TmdsSshSession(PasswordOptions((_, _) => ValueTask.FromResult(SshHostKeyDecision.TrustAndSave)));
        await session.ConnectAsync();
        using var sftp = await session.OpenSftpAsync();
        var entries = await sftp.ListAsync(".");
        Assert.IsTrue(entries.Any(e => e.Path.EndsWith("alpha.txt", StringComparison.Ordinal)), string.Join(", ", entries.Select(e => e.Path)));
        var alpha = Encoding.UTF8.GetString(await sftp.ReadAllBytesAsync("alpha.txt"));
        StringAssert.Contains(alpha, "alpha from sftp");

        var name = $"attoy-it-{Guid.NewGuid():N}.txt";
        var payload = Encoding.UTF8.GetBytes("adapter sftp upload");
        await sftp.WriteAllBytesAsync(name, payload);
        CollectionAssert.AreEqual(payload, await sftp.ReadAllBytesAsync(name));
        await sftp.DeleteFileAsync(name);
        await Assert.ThrowsExactlyAsync<FileNotFoundException>(() => sftp.ReadAllBytesAsync(name));
    }

    [TestMethod]
    public async Task Local_remote_and_socks_forwards_work_through_adapter()
    {
        RequireFixture();
        await using var session = new TmdsSshSession(PasswordOptions((_, _) => ValueTask.FromResult(SshHostKeyDecision.TrustAndSave)));
        await session.ConnectAsync();

        // Local forward with remote DNS resolution (e2esshd resolves echo.gop.test).
        using var local = await session.StartLocalForwardAsync("127.0.0.1", FreePort(), "echo.gop.test", _echoPort);
        Assert.IsGreaterThan(0, local.BoundPort);
        var hello = await EchoAsync(local.BoundPort, "hello");
        StringAssert.Contains(hello, "HELLO");
        await Task.Delay(50);
        Assert.IsGreaterThanOrEqualTo(1, local.Stats.Accepted);
        Assert.IsGreaterThanOrEqualTo(5, local.Stats.BytesUp);
        Assert.IsGreaterThanOrEqualTo(5, local.Stats.BytesDown);

        // Remote forward: server listens on loopback and forwards to our echo endpoint.
        var remotePort = FreePort();
        using var remote = await session.StartRemoteForwardAsync("127.0.0.1", remotePort, "127.0.0.1", _echoPort);
        Assert.IsGreaterThan(0, remote.BoundPort);
        var remoteReply = await EchoAsync(remotePort, "remote");
        StringAssert.Contains(remoteReply, "REMOTE");
        await Task.Delay(50);
        Assert.IsGreaterThanOrEqualTo(1, remote.Stats.Accepted);
        Assert.IsGreaterThanOrEqualTo(6, remote.Stats.BytesUp);
        Assert.IsGreaterThanOrEqualTo(6, remote.Stats.BytesDown);

        // SOCKS5 forward.
        var socksPort = FreePort();
        using var socks = await session.StartSocksForwardAsync("127.0.0.1", socksPort);
        var socksReply = await SocksEchoAsync(socksPort, "echo.gop.test", _echoPort, "socks");
        StringAssert.Contains(socksReply, "SOCKS");
        await Task.Delay(50);
        Assert.IsGreaterThanOrEqualTo(1, socks.Stats.Accepted);
        Assert.IsGreaterThan(0, socks.Stats.BytesUp);
        Assert.IsGreaterThan(0, socks.Stats.BytesDown);
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static async Task<string> EchoAsync(int port, string payload)
    {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, port);
        await using var stream = tcp.GetStream();
        await stream.WriteAsync(Encoding.UTF8.GetBytes(payload + "\n"));
        var buffer = new byte[512];
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var n = await stream.ReadAsync(buffer, cts.Token);
        return Encoding.UTF8.GetString(buffer, 0, n).Trim();
    }

    private static async Task<string> SocksEchoAsync(int proxyPort, string host, int targetPort, string payload)
    {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, proxyPort);
        await using var stream = tcp.GetStream();
        await stream.WriteAsync(new byte[] { 5, 1, 0 });
        var greeting = new byte[2];
        await stream.ReadExactlyAsync(greeting);
        Assert.AreEqual(5, greeting[0]);
        Assert.AreEqual(0, greeting[1]);
        var hostBytes = Encoding.ASCII.GetBytes(host);
        var request = new List<byte> { 5, 1, 0, 3, (byte)hostBytes.Length };
        request.AddRange(hostBytes);
        request.Add((byte)(targetPort >> 8));
        request.Add((byte)(targetPort & 0xff));
        await stream.WriteAsync(request.ToArray());
        var header = new byte[4];
        await stream.ReadExactlyAsync(header);
        Assert.AreEqual(0, header[1], "socks connect failed");
        var skip = header[3] switch
        {
            1 => 4 + 2,
            4 => 16 + 2,
            3 => (await ReadOne()) + 2 + 2,
            _ => throw new InvalidOperationException("bad atyp"),
        };
        var rest = new byte[skip];
        await stream.ReadExactlyAsync(rest);
        await stream.WriteAsync(Encoding.UTF8.GetBytes(payload + "\n"));
        var buffer = new byte[512];
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var n = await stream.ReadAsync(buffer, cts.Token);
        return Encoding.UTF8.GetString(buffer, 0, n).Trim();

        async Task<int> ReadOne()
        {
            var b = new byte[1];
            await stream.ReadExactlyAsync(b);
            return b[0];
        }
    }

    private static string MakeFakeEd25519Key()
    {
        using var ms = new MemoryStream();
        WriteSshString(ms, Encoding.ASCII.GetBytes("ssh-ed25519"));
        WriteSshString(ms, new byte[32]);
        return Convert.ToBase64String(ms.ToArray());

        static void WriteSshString(Stream s, byte[] data)
        {
            s.WriteByte((byte)(data.Length >> 24));
            s.WriteByte((byte)(data.Length >> 16));
            s.WriteByte((byte)(data.Length >> 8));
            s.WriteByte((byte)data.Length);
            s.Write(data);
        }
    }

    [TestMethod]
    public async Task Batch_prompt_handler_answers_keyboard_interactive_rounds()
    {
        RequireFixture();
        if (_kbiPort == 0) Assert.Inconclusive("set ATTOY_SSH_IT_KBI_PORT to exercise batch keyboard-interactive");
        var batches = new List<IReadOnlyList<SshPrompt>>();
        var options = new SshConnectOptions
        {
            Host = "127.0.0.1",
            Port = _kbiPort,
            User = "spike",
            KnownHostsPath = Path.Combine(_dir, "known_hosts_kbi_batch"),
            BatchPromptHandler = (host, port, user, prompts, attempt, _) =>
            {
                batches.Add(prompts);
                IReadOnlyList<string> answers = prompts.Select(prompt =>
                    prompt.Prompt.Contains("Verification", StringComparison.OrdinalIgnoreCase) ? "123456" : "secret").ToList();
                return ValueTask.FromResult<IReadOnlyList<string>?>(answers);
            },
            HostKeyVerifier = (_, _) => ValueTask.FromResult(SshHostKeyDecision.TrustAndSave),
        };
        await using var session = new TmdsSshSession(options);
        await session.ConnectAsync();
        await AssertShellMarkerAsync(session);
        Assert.IsNotEmpty(batches);
        var all = batches.SelectMany(batch => batch).ToList();
        Assert.IsGreaterThanOrEqualTo(2, all.Count);
        Assert.IsTrue(all.Any(prompt => prompt.Prompt.Contains("Verification", StringComparison.OrdinalIgnoreCase)));
    }

}
