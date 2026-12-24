using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Renci.SshNet;
using Renci.SshNet.Common;
using Tmds.Ssh;
using SshNetClient = Renci.SshNet.SshClient;
using SshNetSftp = Renci.SshNet.SftpClient;
using TmdsClient = Tmds.Ssh.SshClient;

// SSH stack spike: compares SSH.NET (2026.0.1) and Tmds.Ssh (0.91.0) against
// the loopback e2esshd fixture.
var options = new Dictionary<string, string>();
for (var i = 0; i < args.Length - 1; i += 2) options[args[i].TrimStart('-')] = args[i + 1];
string Opt(string name, string fallback) => options.TryGetValue(name, out var value) ? value : fallback;
var host = Opt("host", "127.0.0.1");
var port = int.Parse(Opt("port", "22261"));
var kbiPort = int.Parse(Opt("kbi-port", "22262"));
var jumpPort = int.Parse(Opt("jump-port", "22263"));
var echoHost = Opt("echo-host", "127.0.0.1");
var echoPort = int.Parse(Opt("echo-port", "0"));
var identity = Opt("identity", "");
var passphrase = Opt("passphrase", "key-secret");
var user = Opt("user", "spike");
var password = Opt("password", "secret");
var otp = Opt("otp", "123456");
var knownHostsFile = Path.Combine(Path.GetTempPath(), $"attoy-spike-known-hosts-{Environment.ProcessId}");

var results = new List<(string Library, string Scenario, bool Ok, long Ms, string Detail)>();
async Task Run(string library, string scenario, Func<Task<string>> action)
{
    var sw = Stopwatch.StartNew();
    try
    {
        var detail = await action();
        results.Add((library, scenario, true, sw.ElapsedMilliseconds, detail));
    }
    catch (Exception ex)
    {
        results.Add((library, scenario, false, sw.ElapsedMilliseconds, ex.GetType().Name + ": " + ex.Message));
    }
}

static int FreePort()
{
    using var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    return ((IPEndPoint)listener.LocalEndpoint).Port;
}

static async Task<string> EchoThroughAsync(int localPort, string payload)
{
    using var tcp = new TcpClient();
    await tcp.ConnectAsync(IPAddress.Loopback, localPort);
    await using var stream = tcp.GetStream();
    await stream.WriteAsync(Encoding.UTF8.GetBytes(payload + "\n"));
    var buffer = new byte[1024];
    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    var read = await stream.ReadAsync(buffer, cts.Token);
    if (read <= 0) throw new IOException("echo closed without response");
    return Encoding.UTF8.GetString(buffer, 0, read).Trim();
}

if (echoPort == 0) { Console.Error.WriteLine("--echo-port is required"); return 2; }
if (identity.Length == 0) { Console.Error.WriteLine("--identity is required"); return 2; }

// ---------------- SSH.NET ----------------
await Run("SSH.NET", "password", async () =>
{
    using var client = new SshNetClient(host, port, user, password);
    string? fingerprint = null;
    client.HostKeyReceived += (_, e) => { fingerprint = e.FingerPrintSHA256; e.CanTrust = true; };
    client.Connect();
    var shell = client.CreateShellStream("xterm-256color", 80, 24, 640, 480, 4096);
    shell.WriteLine("echo ATTOY_SPIKE_$((40+2))");
    var output = new StringBuilder();
    var deadline = DateTime.UtcNow.AddSeconds(5);
    while (DateTime.UtcNow < deadline && !output.ToString().Contains("ATTOY_SPIKE_42"))
    {
        if (shell.DataAvailable)
        {
            var buf = new byte[2048];
            var n = shell.Read(buf, 0, buf.Length);
            if (n > 0) output.Append(Encoding.UTF8.GetString(buf, 0, n));
        }
        else await Task.Delay(30);
    }
    client.Disconnect();
    if (!output.ToString().Contains("ATTOY_SPIKE_42")) throw new Exception("shell marker not seen: " + output.ToString().Replace("\r", ""));
    return $"connected, shell marker ok, hostKey={fingerprint?[..16]}…";
});

await Run("SSH.NET", "private-key", async () =>
{
    using var key = new PrivateKeyFile(identity, passphrase);
    var info = new ConnectionInfo(host, port, user, new PrivateKeyAuthenticationMethod(user, key));
    using var client = new SshNetClient(info);
    client.HostKeyReceived += (_, e) => e.CanTrust = true;
    client.Connect();
    var ok = client.IsConnected;
    client.Disconnect();
    if (!ok) throw new Exception("not connected");
    return "private key (encrypted Ed25519) accepted";
});

await Run("SSH.NET", "keyboard-interactive", async () =>
{
    var kbi = new KeyboardInteractiveAuthenticationMethod(user);
    kbi.AuthenticationPrompt += (_, e) =>
    {
        foreach (var prompt in e.Prompts)
            prompt.Response = prompt.Request.Contains("Verification", StringComparison.OrdinalIgnoreCase) ? otp : password;
    };
    var info = new ConnectionInfo(host, kbiPort, user, kbi);
    using var client = new SshNetClient(info);
    client.HostKeyReceived += (_, e) => e.CanTrust = true;
    client.Connect();
    var ok = client.IsConnected;
    client.Disconnect();
    if (!ok) throw new Exception("not connected");
    return "multi-prompt keyboard-interactive answered (Password + Verification code)";
});

await Run("SSH.NET", "sftp", async () =>
{
    using var sftp = new SshNetSftp(host, port, user, password);
    sftp.HostKeyReceived += (_, e) => e.CanTrust = true;
    sftp.Connect();
    var entries = sftp.ListDirectory(".").Select(e => e.Name).Where(n => n is not "." and not "..").ToList();
    string alpha;
    using (var stream = sftp.OpenRead("alpha.txt"))
    using (var reader = new StreamReader(stream)) alpha = await reader.ReadToEndAsync();
    var path = $"attoy-spike-{Guid.NewGuid():N}.txt";
    var bytes = Encoding.UTF8.GetBytes("spike upload");
    sftp.UploadFile(new MemoryStream(bytes), path);
    using (var stream = sftp.OpenRead(path))
    using (var ms = new MemoryStream()) { await stream.CopyToAsync(ms); if (ms.Length != bytes.Length) throw new Exception("uploaded length mismatch"); }
    sftp.DeleteFile(path);
    sftp.Disconnect();
    if (alpha.Length == 0) throw new Exception("alpha.txt empty");
    return $"listed [{string.Join(", ", entries)}], read alpha.txt ({alpha.Length} chars), upload+read+delete ok";
});

await Run("SSH.NET", "local-forward", async () =>
{
    using var client = new SshNetClient(host, port, user, password);
    client.HostKeyReceived += (_, e) => e.CanTrust = true;
    client.Connect();
    var localPort = FreePort();
    var forward = new ForwardedPortLocal("127.0.0.1", (uint)localPort, echoHost, (uint)echoPort);
    client.AddForwardedPort(forward);
    forward.Start();
    var reply = await EchoThroughAsync(localPort, "hello");
    forward.Stop();
    client.Disconnect();
    if (!reply.Contains("HELLO", StringComparison.OrdinalIgnoreCase)) throw new Exception("unexpected echo reply: " + reply);
    return $"127.0.0.1:{localPort} -> {echoHost}:{echoPort} reply '{reply}'";
});

await Run("SSH.NET", "remote-forward", async () =>
{
    using var client = new SshNetClient(host, port, user, password);
    client.HostKeyReceived += (_, e) => e.CanTrust = true;
    client.Connect();
    var remotePort = FreePort();
    var forward = new ForwardedPortRemote("127.0.0.1", (uint)remotePort, "127.0.0.1", (uint)echoPort);
    client.AddForwardedPort(forward);
    forward.Start();
    var reply = await EchoThroughAsync(remotePort, "remote");
    forward.Stop();
    client.Disconnect();
    if (!reply.Contains("REMOTE", StringComparison.OrdinalIgnoreCase)) throw new Exception("unexpected echo reply: " + reply);
    return $"server 127.0.0.1:{remotePort} -> 127.0.0.1:{echoPort} reply '{reply}'";
});

await Run("SSH.NET", "jump-forward", async () =>
{
    using var jump = new SshNetClient(host, port, user, password);
    jump.HostKeyReceived += (_, e) => e.CanTrust = true;
    jump.Connect();
    var localPort = FreePort();
    var forward = new ForwardedPortLocal("127.0.0.1", (uint)localPort, host, (uint)jumpPort);
    jump.AddForwardedPort(forward);
    forward.Start();
    using var target = new SshNetClient("127.0.0.1", localPort, user, password);
    string? fp = null;
    target.HostKeyReceived += (_, e) => { fp = e.FingerPrintSHA256; e.CanTrust = true; };
    target.Connect();
    var ok = target.IsConnected;
    target.Disconnect();
    forward.Stop();
    jump.Disconnect();
    if (!ok) throw new Exception("not connected through jump forward");
    return $"second server via direct-tcpip jump, hostKey={fp?[..16]}…";
});

// ---------------- Tmds.Ssh ----------------
SshClientSettings BaseSettings(int targetPort, Credential credential)
{
    var settings = new SshClientSettings($"{user}@{host}:{targetPort}")
    {
        ConnectTimeout = TimeSpan.FromSeconds(10),
        UserKnownHostsFilePaths = [knownHostsFile],
        GlobalKnownHostsFilePaths = [],
        UpdateKnownHostsFileAfterAuthentication = false,
    };
    settings.Credentials = [credential];
    return settings;
}

static async Task<string> ShellMarkerTmds(TmdsClient client)
{
    using var proc = await client.ExecuteShellAsync(new ExecuteOptions
    {
        AllocateTerminal = true,
        TerminalType = "xterm-256color",
        TerminalSize = new TerminalSize(80, 24, 640, 480),
    });
    await proc.WriteLineAsync("echo ATTOY_SPIKE_$((40+2))");
    var output = new StringBuilder();
    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    try
    {
        while (!output.ToString().Contains("ATTOY_SPIKE_42"))
        {
            var (_, line) = await proc.ReadLineAsync(cts.Token);
            if (line is null) break;
            output.AppendLine(line);
        }
    }
    catch (OperationCanceledException) { }
    if (!output.ToString().Contains("ATTOY_SPIKE_42"))
        throw new Exception("shell marker not seen: " + output.ToString().Replace("\r", ""));
    return "shell marker ok";
}

await Run("Tmds.Ssh", "password", async () =>
{
    var settings = BaseSettings(port, new PasswordCredential(password));
    string? fingerprint = null;
    settings.HostAuthentication = (ctx, _) =>
    {
        fingerprint = ctx.ConnectionInfo.ServerKey.Key.SHA256FingerPrint;
        return ValueTask.FromResult(true);
    };
    using var client = new TmdsClient(settings);
    await client.ConnectAsync();
    var shell = await ShellMarkerTmds(client);
    return $"connected, {shell}, hostKey={fingerprint}";
});

await Run("Tmds.Ssh", "private-key", async () =>
{
    var settings = BaseSettings(port, new PrivateKeyCredential(identity, passphrase, "spike"));
    settings.HostAuthentication = (_, _) => ValueTask.FromResult(true);
    using var client = new TmdsClient(settings);
    await client.ConnectAsync();
    var shell = await ShellMarkerTmds(client);
    return $"private key accepted, {shell}";
});

await Run("Tmds.Ssh", "keyboard-interactive", async () =>
{
    var settings = BaseSettings(kbiPort, new KeyboardInteractiveCredential((ctx, _) =>
    {
        IReadOnlyList<string> answers = ctx.Prompts
            .Select(p => p.Text.Contains("Verification", StringComparison.OrdinalIgnoreCase) ? otp : password)
            .ToArray();
        return ValueTask.FromResult<IReadOnlyList<string>?>(answers);
    }));
    settings.HostAuthentication = (_, _) => ValueTask.FromResult(true);
    using var client = new TmdsClient(settings);
    await client.ConnectAsync();
    var shell = await ShellMarkerTmds(client);
    return $"keyboard-interactive answered, {shell}";
});

await Run("Tmds.Ssh", "sftp", async () =>
{
    var settings = BaseSettings(port, new PasswordCredential(password));
    settings.HostAuthentication = (_, _) => ValueTask.FromResult(true);
    using var client = new TmdsClient(settings);
    await client.ConnectAsync();
    using var sftp = await client.OpenSftpClientAsync();
    var names = new List<string>();
    await foreach (var entry in sftp.GetDirectory(".").GetDirectoryEntriesAsync(""))
        names.Add(entry.Path);
    string alpha;
    await using (var file = await sftp.OpenFileAsync("alpha.txt", FileAccess.Read, new FileOpenOptions()))
    {
        if (file is null) throw new Exception("alpha.txt not found in working directory");
        using var reader = new StreamReader(file);
        alpha = await reader.ReadToEndAsync();
    }
    var path = $"attoy-spike-{Guid.NewGuid():N}.txt";
    var bytes = Encoding.UTF8.GetBytes("spike upload");
    await sftp.UploadFileAsync(new MemoryStream(bytes), path, false, UnixFilePermissions.UserRead | UnixFilePermissions.UserWrite);
    await using (var file = await sftp.OpenFileAsync(path, FileAccess.Read, new FileOpenOptions()))
    {
        if (file is null) throw new Exception("uploaded file missing");
        using var ms = new MemoryStream();
        await file.CopyToAsync(ms);
        if (ms.Length != bytes.Length) throw new Exception("uploaded length mismatch");
    }
    await sftp.DeleteFileAsync(path);
    if (alpha.Length == 0) throw new Exception("alpha.txt empty");
    return $"listed [{string.Join(", ", names)}], read alpha.txt ({alpha.Length} chars), upload+read+delete ok";
});

await Run("Tmds.Ssh", "local-forward+remote-dns", async () =>
{
    var settings = BaseSettings(port, new PasswordCredential(password));
    settings.HostAuthentication = (_, _) => ValueTask.FromResult(true);
    using var client = new TmdsClient(settings);
    await client.ConnectAsync();
    var localPort = FreePort();
    using var forward = await client.StartForwardAsync(
        new IPEndPoint(IPAddress.Loopback, localPort),
        new RemoteHostEndPoint("echo.gop.test", echoPort));
    var reply = await EchoThroughAsync(localPort, "hello");
    if (!reply.Contains("HELLO", StringComparison.OrdinalIgnoreCase)) throw new Exception("unexpected echo reply: " + reply);
    return $"127.0.0.1:{localPort} -> remote DNS echo.gop.test:{echoPort} reply '{reply}'";
});

await Run("Tmds.Ssh", "remote-forward", async () =>
{
    var settings = BaseSettings(port, new PasswordCredential(password));
    settings.HostAuthentication = (_, _) => ValueTask.FromResult(true);
    using var client = new TmdsClient(settings);
    await client.ConnectAsync();
    var remotePort = FreePort();
    using var forward = await client.StartRemoteForwardAsync(
        new RemoteIPListenEndPoint("127.0.0.1", remotePort),
        new IPEndPoint(IPAddress.Loopback, echoPort));
    var reply = await EchoThroughAsync(remotePort, "remote");
    if (!reply.Contains("REMOTE", StringComparison.OrdinalIgnoreCase)) throw new Exception("unexpected echo reply: " + reply);
    return $"server 127.0.0.1:{remotePort} -> 127.0.0.1:{echoPort} reply '{reply}'";
});

await Run("Tmds.Ssh", "socks-forward", async () =>
{
    var settings = BaseSettings(port, new PasswordCredential(password));
    settings.HostAuthentication = (_, _) => ValueTask.FromResult(true);
    using var client = new TmdsClient(settings);
    await client.ConnectAsync();
    var localPort = FreePort();
    using var forward = await client.StartSocksForwardAsync(new IPEndPoint(IPAddress.Loopback, localPort));
    using var tcp = new TcpClient();
    await tcp.ConnectAsync(IPAddress.Loopback, localPort);
    await using var stream = tcp.GetStream();
    await stream.WriteAsync(new byte[] { 5, 1, 0 });
    var greet = new byte[2];
    await stream.ReadExactlyAsync(greet);
    if (greet[0] != 5 || greet[1] != 0) throw new Exception("socks greeting rejected");
    var hostBytes = Encoding.ASCII.GetBytes("echo.gop.test");
    var request = new List<byte> { 5, 1, 0, 3, (byte)hostBytes.Length };
    request.AddRange(hostBytes);
    request.Add((byte)(echoPort >> 8));
    request.Add((byte)(echoPort & 0xff));
    await stream.WriteAsync(request.ToArray());
    var replyHeader = new byte[4];
    await stream.ReadExactlyAsync(replyHeader);
    if (replyHeader[1] != 0) throw new Exception("socks connect failed: " + replyHeader[1]);
    int skip = replyHeader[3] switch
    {
        1 => 4 + 2,
        4 => 16 + 2,
        3 => (await ReadOne(stream)) + 2 + 2,
        _ => throw new Exception("bad atyp"),
    };
    var skipBuf = new byte[skip];
    await stream.ReadExactlyAsync(skipBuf);
    await stream.WriteAsync(Encoding.UTF8.GetBytes("socks\n"));
    var buf = new byte[256];
    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    var n = await stream.ReadAsync(buf, cts.Token);
    var text = Encoding.UTF8.GetString(buf, 0, n).Trim();
    if (!text.Contains("SOCKS", StringComparison.OrdinalIgnoreCase)) throw new Exception("unexpected echo reply: " + text);
    return $"SOCKS5 CONNECT echo.gop.test:{echoPort} reply '{text}'";

    static async Task<int> ReadOne(Stream s)
    {
        var b = new byte[1];
        await s.ReadExactlyAsync(b);
        return b[0];
    }
});

await Run("Tmds.Ssh", "jump-forward", async () =>
{
    var settings = BaseSettings(port, new PasswordCredential(password));
    settings.HostAuthentication = (_, _) => ValueTask.FromResult(true);
    using var jump = new TmdsClient(settings);
    await jump.ConnectAsync();
    var localPort = FreePort();
    using var forward = await jump.StartForwardAsync(
        new IPEndPoint(IPAddress.Loopback, localPort),
        new RemoteIPEndPoint(IPAddress.Loopback, jumpPort));
    var targetSettings = BaseSettings(localPort, new PasswordCredential(password));
    string? fp = null;
    targetSettings.HostAuthentication = (ctx, _) =>
    {
        fp = ctx.ConnectionInfo.ServerKey.Key.SHA256FingerPrint;
        return ValueTask.FromResult(true);
    };
    using var target = new TmdsClient(targetSettings);
    await target.ConnectAsync();
    var shell = await ShellMarkerTmds(target);
    return $"second server via direct-tcpip jump, {shell}, hostKey={fp}";
});

// ---------------- report ----------------
Console.WriteLine();
Console.WriteLine("| Library | Scenario | Result | ms | Detail |");
Console.WriteLine("| --- | --- | --- | ---: | --- |");
foreach (var r in results)
    Console.WriteLine($"| {r.Library} | {r.Scenario} | {(r.Ok ? "PASS" : "FAIL")} | {r.Ms} | {r.Detail.Replace("|", "/")} |");
Console.WriteLine();
var failed = results.Count(r => !r.Ok);
Console.WriteLine($"Total: {results.Count}, passed: {results.Count - failed}, failed: {failed}");
try { File.Delete(knownHostsFile); } catch (IOException) { }
return failed == 0 ? 0 : 1;
