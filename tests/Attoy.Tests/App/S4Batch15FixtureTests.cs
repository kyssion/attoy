using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Attoy.App.ViewModels;
using Attoy.Core.Hosts;
using Attoy.Protocols.Ssh;

namespace Attoy.Tests.App;

[TestClass]
public sealed class S4Batch15FixtureTests
{
    private string _dir = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-s4-b15-fixture-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private async Task<TmdsSshSession> ConnectAsync()
    {
        var port = int.TryParse(Environment.GetEnvironmentVariable("ATTOY_SSH_IT_PORT"), out var p) ? p : 0;
        if (port == 0) Assert.Inconclusive("set ATTOY_SSH_IT_PORT to run e2esshd fixture test");
        var session = new TmdsSshSession(new SshConnectOptions
        {
            Host = "127.0.0.1",
            Port = port,
            User = "spike",
            Password = "secret",
            KnownHostsPath = Path.Combine(_dir, "known_hosts"),
            HostKeyVerifier = (_, _) => ValueTask.FromResult(SshHostKeyDecision.TrustAndSave),
        });
        await session.ConnectAsync();
        return session;
    }

    [TestMethod]
    public async Task Sftp_small_file_upload_download_throughput_baseline_over_e2esshd()
    {
        await using var session = await ConnectAsync();
        var sftp = await session.OpenSftpAsync();
        var payload = new byte[512 * 1024];
        new Random(12345).NextBytes(payload);
        var remote = $"throughput-{Guid.NewGuid():N}.bin";
        var local = Path.Combine(_dir, "throughput-download.bin");
        var sw = Stopwatch.StartNew();
        await sftp.WriteAllBytesAsync(remote, payload, overwrite: true);
        sw.Stop();
        var uploadMb = payload.Length / (1024.0 * 1024.0) / Math.Max(0.001, sw.Elapsed.TotalSeconds);
        Console.WriteLine($"s4_sftp_upload_512k_ms: {sw.ElapsedMilliseconds} throughput_mb_s: {uploadMb:0.00}");
        Assert.AreEqual(payload.Length, await sftp.GetFileLengthAsync(remote));

        sw.Restart();
        await sftp.DownloadFileAsync(remote, local, overwrite: true);
        sw.Stop();
        var downloadMb = payload.Length / (1024.0 * 1024.0) / Math.Max(0.001, sw.Elapsed.TotalSeconds);
        Console.WriteLine($"s4_sftp_download_512k_ms: {sw.ElapsedMilliseconds} throughput_mb_s: {downloadMb:0.00}");
        CollectionAssert.AreEqual(payload, await File.ReadAllBytesAsync(local));
        Assert.IsGreaterThan(0.1, uploadMb, "SFTP upload baseline too slow");
        Assert.IsGreaterThan(0.1, downloadMb, "SFTP download baseline too slow");
    }

    [TestMethod]
    public async Task Local_forward_throughput_baseline_over_e2esshd()
    {
        var echoPort = int.TryParse(Environment.GetEnvironmentVariable("ATTOY_SSH_IT_ECHO_PORT"), out var e) ? e : 0;
        if (echoPort == 0) Assert.Inconclusive("set ATTOY_SSH_IT_ECHO_PORT to run e2esshd forward throughput test");
        await using var session = await ConnectAsync();
        using var forward = await session.StartLocalForwardAsync("127.0.0.1", 0, "echo.gop.test", echoPort);
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, forward.BoundPort);
        var stream = tcp.GetStream();
        var payload = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("abcdefgh", 4096))); // 32 KiB, echo server upper-cases
        var expected = Encoding.ASCII.GetBytes(Encoding.ASCII.GetString(payload).ToUpperInvariant());
        var sw = Stopwatch.StartNew();
        var writeTask = stream.WriteAsync(payload);
        var received = new byte[payload.Length];
        var offset = 0;
        while (offset < received.Length)
        {
            var n = await stream.ReadAsync(received.AsMemory(offset, Math.Min(8192, received.Length - offset)));
            if (n <= 0) break;
            offset += n;
        }
        await writeTask;
        sw.Stop();
        CollectionAssert.AreEqual(expected, received[..offset]);
        var mb = received.Length / (1024.0 * 1024.0) / Math.Max(0.001, sw.Elapsed.TotalSeconds);
        Console.WriteLine($"s4_forward_64k_ms: {sw.ElapsedMilliseconds} throughput_mb_s: {mb:0.00}");
        Assert.IsGreaterThan(0.05, mb, "local forward throughput baseline too slow");
    }

    [TestMethod]
    public async Task Duplicated_ssh_session_reuses_connection_and_closes_without_killing_original()
    {
        var port = int.TryParse(Environment.GetEnvironmentVariable("ATTOY_SSH_IT_PORT"), out var p) ? p : 0;
        if (port == 0) Assert.Inconclusive("set ATTOY_SSH_IT_PORT to run e2esshd reuse test");
        var host = new Host { Id = "fixture-reuse", Label = "reuse", Address = "127.0.0.1", Port = port, User = "spike", Protocol = HostProtocol.Ssh };
        var options = new SshConnectOptions
        {
            Host = "127.0.0.1",
            Port = port,
            User = "spike",
            Password = "secret",
            KnownHostsPath = Path.Combine(_dir, "known_hosts"),
            HostKeyVerifier = (_, _) => ValueTask.FromResult(SshHostKeyDecision.TrustAndSave),
        };
        var original = new SshTerminalViewModel(host, options);
        await original.StartAsync();
        Assert.IsTrue(original.IsConnected, original.StatusText);
        try
        {
            var clone = original.DuplicateSession() as SshTerminalViewModel;
            Assert.IsNotNull(clone);
            Assert.IsTrue(clone.IsReusingConnection);
            Assert.AreSame(original.Session, clone.Session);
            await clone.StartAsync();
            Assert.IsTrue(clone.IsConnected, clone.StatusText);
            Assert.AreSame(original.Session, clone.Session);
            StringAssert.Contains(clone.Subtitle, "复用");
            clone.Close();
            await Task.Delay(100);
            Assert.IsTrue(original.IsConnected);
            Assert.IsTrue(original.Session.IsConnected);
        }
        finally
        {
            original.Close();
        }
    }
}
