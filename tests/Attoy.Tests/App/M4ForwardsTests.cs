using System.Net;
using System.Net.Sockets;
using System.Text;
using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.Core.Forwards;
using Attoy.Core.Hosts;
using Attoy.Core.Settings;
using Attoy.Infrastructure.Storage;
using Attoy.Protocols.Ssh;

namespace Attoy.Tests.App;

[TestClass]
public sealed class ForwardsTests
{
    private string _dir = null!;
    private ConfigStore _store = null!;
    private HostCatalog _hosts = null!;
    private ForwardCatalog _catalog = null!;
    private Host _host = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-fw-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _store = ConfigStore.Open(Path.Combine(_dir, "config.db"));
        _hosts = new HostCatalog(_store);
        _catalog = new ForwardCatalog(_store);
        _host = _hosts.Add(new Host { Label = "web", Address = "10.0.0.8", Port = 22, User = "deploy" });
    }

    [TestCleanup]
    public void Cleanup()
    {
        _store.Dispose();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public void Catalog_crud_validation_and_conflict()
    {
        var rule = _catalog.Add(new ForwardRule
        {
            Name = " local web ",
            HostId = _host.Id,
            Type = ForwardType.Local,
            BindAddress = "127.0.0.1",
            BindPort = 18080,
            TargetHost = "127.0.0.1",
            TargetPort = 80,
        });
        StringAssert.StartsWith(rule.Id, "fwd_");
        Assert.AreEqual("local web", rule.Name);
        Assert.HasCount(1, _catalog.List());

        var rev = _catalog.GetRevision(rule.Id)!;
        var updated = _catalog.Update(rule with { Name = "renamed", BindPort = 18081 }, rev);
        Assert.AreEqual("renamed", updated.Name);
        Assert.AreEqual(18081, updated.BindPort);
        Assert.ThrowsExactly<Attoy.Core.Records.ConfigConflictException>(() =>
            _catalog.Update(rule with { Name = "stale" }, rev));

        Assert.ThrowsExactly<ForwardValidationException>(() => _catalog.Add(new ForwardRule
        {
            Name = "bad",
            HostId = _host.Id,
            Type = ForwardType.Local,
            BindPort = 0,
            TargetHost = "",
        }));
        Assert.ThrowsExactly<ForwardValidationException>(() => _catalog.Add(new ForwardRule
        {
            Name = "bad-address",
            HostId = _host.Id,
            Type = ForwardType.Socks5,
            BindAddress = "not an address",
            BindPort = 1080,
        }));

        _catalog.Delete(rule.Id);
        Assert.IsEmpty(_catalog.List());
        Assert.ThrowsExactly<ForwardNotFoundException>(() => _catalog.Delete(rule.Id));
    }

    [TestMethod]
    public async Task Http_connect_forward_tunnels_bytes_and_tracks_stats()
    {
        var echoListener = new TcpListener(IPAddress.Loopback, 0);
        echoListener.Start();
        var echoPort = ((IPEndPoint)echoListener.LocalEndpoint).Port;
        using var echoCts = new CancellationTokenSource();
        var echoTask = Task.Run(async () =>
        {
            try
            {
                while (!echoCts.IsCancellationRequested)
                {
                    var client = await echoListener.AcceptTcpClientAsync(echoCts.Token);
                    _ = Task.Run(async () =>
                    {
                        using (client)
                        {
                            var stream = client.GetStream();
                            var buffer = new byte[1024];
                            int read;
                            while ((read = await stream.ReadAsync(buffer)) > 0)
                            {
                                await stream.WriteAsync(buffer.AsMemory(0, read));
                            }
                        }
                    });
                }
            }
            catch (OperationCanceledException) { }
            catch (SocketException) { }
        });

        var proxy = HttpConnectForward.Start(new IPEndPoint(IPAddress.Loopback, 0), async (host, port, ct) =>
        {
            var tcp = new TcpClient();
            await tcp.ConnectAsync(host, port, ct);
            return tcp.GetStream();
        });
        try
        {
            var proxyPort = ((IPEndPoint)proxy.ListenEndPoint).Port;
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, proxyPort);
            var stream = client.GetStream();
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"CONNECT 127.0.0.1:{echoPort} HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n"));
            var headerBuffer = new byte[512];
            var headerRead = await stream.ReadAsync(headerBuffer);
            var header = Encoding.ASCII.GetString(headerBuffer, 0, headerRead);
            StringAssert.Contains(header, "200 Connection Established");
            await stream.WriteAsync("ping-http-connect"u8.ToArray());
            var reply = new byte[64];
            var n = await stream.ReadAsync(reply);
            Assert.AreEqual("ping-http-connect", Encoding.UTF8.GetString(reply, 0, n));
            await Task.Delay(50);
            Assert.AreEqual(1, proxy.Stats.Accepted);
            Assert.IsGreaterThanOrEqualTo(17, proxy.Stats.BytesUp);
            Assert.IsGreaterThanOrEqualTo(17, proxy.Stats.BytesDown);

            // Unsupported method returns 405.
            using var badClient = new TcpClient();
            await badClient.ConnectAsync(IPAddress.Loopback, proxyPort);
            var badStream = badClient.GetStream();
            await badStream.WriteAsync("GET / HTTP/1.1\r\n\r\n"u8.ToArray());
            var badReply = new byte[128];
            var badRead = await badStream.ReadAsync(badReply);
            StringAssert.Contains(Encoding.ASCII.GetString(badReply, 0, badRead), "405");
        }
        finally
        {
            proxy.Dispose();
            echoCts.Cancel();
            echoListener.Stop();
            try { await echoTask; } catch (Exception) { }
        }
    }

    [TestMethod]
    public async Task Forward_manager_waiting_and_stop_states()
    {
        using var manager = new ForwardManager();
        var events = new List<ForwardRuntimeInfo>();
        manager.StateChanged += events.Add;
        var rule = new ForwardRule { Id = "fwd_test", Name = "r", HostId = _host.Id, Type = ForwardType.Socks5, BindPort = 1080 };
        var info = await manager.StartAsync(rule, null);
        Assert.AreEqual(ForwardState.Waiting, info.State);
        StringAssert.Contains(info.Error, "等待 SSH 连接");
        manager.MarkWaiting(rule.Id, "manual");
        Assert.AreEqual("manual", manager.GetInfo(rule.Id).Error);
        manager.Stop(rule.Id);
        Assert.AreEqual(ForwardState.Stopped, manager.GetInfo(rule.Id).State);
        Assert.IsGreaterThanOrEqualTo(3, events.Count);
    }

    [TestMethod]
    public void Page_crud_start_stop_runtime_and_validation()
    {
        using var manager = new ForwardManager();
        var vm = new ForwardsPageViewModel(_catalog, _hosts, manager);
        Assert.IsFalse(vm.HasRules);
        Assert.AreEqual("端口转发", vm.Title);

        vm.BeginNewCommand.Execute(null);
        Assert.IsNotNull(vm.SelectedHost);
        vm.Name = "proxy";
        vm.SelectedType = vm.TypeOptions.First(option => option.Value == ForwardType.Socks5);
        Assert.IsFalse(vm.ShowTargetFields);
        vm.BindAddress = "0.0.0.0";
        Assert.IsTrue(vm.HasBindWarning);
        vm.BindPortText = "1080";
        vm.SaveCommand.Execute(null);
        Assert.IsFalse(vm.HasError, vm.ErrorMessage);
        Assert.IsFalse(vm.IsEditorOpen);
        Assert.HasCount(1, vm.Rules);
        Assert.AreEqual("proxy", vm.Rules[0].Name);
        Assert.AreEqual("SOCKS5", vm.Rules[0].TypeLabel);
        Assert.AreEqual("已停止", vm.Rules[0].StatusText);

        vm.SelectedRule = vm.Rules[0];
        Assert.IsTrue(vm.IsEditorOpen);
        ForwardRule? started = null;
        ForwardRule? stopped = null;
        vm.StartRequested += rule => started = rule;
        vm.StopRequested += rule => stopped = rule;
        vm.StartSelectedCommand.Execute(null);
        Assert.IsNotNull(started);
        Assert.AreEqual("proxy", started.Name);
        var ruleId = started.Id;
        vm.UpdateRuntime(new ForwardRuntimeInfo(ruleId, ForwardState.Running, "", new ForwardStats(), 1080));
        Assert.AreEqual("运行中 · 端口 1080", vm.Rules[0].StatusText);
        StringAssert.Contains(vm.Rules[0].StatsText, "连接");
        vm.StopSelectedCommand.Execute(null);
        Assert.IsNotNull(stopped);
        manager.MarkWaiting(ruleId, "waiting test");
        Assert.AreEqual("等待 SSH 连接", vm.Rules[0].StatusText);

        vm.BindPortText = "abc";
        vm.SaveCommand.Execute(null);
        Assert.IsTrue(vm.HasError);
        StringAssert.Contains(vm.ErrorMessage, "监听端口");
        vm.BindPortText = "1081";
        vm.SaveCommand.Execute(null);
        Assert.AreEqual(1081, _catalog.List()[0].BindPort);
        vm.SelectedRule = vm.Rules[0];

        vm.RequestDeleteCommand.Execute(null);
        Assert.IsTrue(vm.IsDeleteConfirming);
        vm.ConfirmDeleteCommand.Execute(null);
        Assert.IsEmpty(vm.Rules);
        Assert.IsEmpty(_catalog.List());
    }

    [TestMethod]
    public async Task Tcp_stats_relay_counts_local_connections_and_bytes()
    {
        var echo = new TcpListener(IPAddress.Loopback, 0);
        echo.Start();
        var echoPort = ((IPEndPoint)echo.LocalEndpoint).Port;
        using var cts = new CancellationTokenSource();
        var echoTask = Task.Run(async () =>
        {
            try
            {
                while (!cts.IsCancellationRequested)
                {
                    var client = await echo.AcceptTcpClientAsync(cts.Token);
                    _ = Task.Run(async () =>
                    {
                        using (client)
                        {
                            var stream = client.GetStream();
                            var buffer = new byte[512];
                            int n;
                            while ((n = await stream.ReadAsync(buffer)) > 0)
                                await stream.WriteAsync(buffer.AsMemory(0, n));
                        }
                    });
                }
            }
            catch (Exception) { }
        });
        using var relay = TcpStatsRelay.Start(new IPEndPoint(IPAddress.Loopback, 0), "127.0.0.1", echoPort);
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, relay.BoundPort);
        var s = tcp.GetStream();
        await s.WriteAsync("relay-bytes"u8.ToArray());
        var buffer = new byte[64];
        var read = await s.ReadAsync(buffer);
        Assert.AreEqual("relay-bytes", Encoding.UTF8.GetString(buffer, 0, read));
        await Task.Delay(50);
        Assert.AreEqual(1, relay.Stats.Accepted);
        Assert.IsGreaterThanOrEqualTo(11, relay.Stats.BytesUp);
        Assert.IsGreaterThanOrEqualTo(11, relay.Stats.BytesDown);
        cts.Cancel();
        echo.Stop();
        try { await echoTask; } catch (Exception) { }
    }

    [TestMethod]
    public async Task Forward_manager_runs_all_four_types_with_stats_over_e2esshd()
    {
        var port = int.TryParse(Environment.GetEnvironmentVariable("ATTOY_SSH_IT_PORT"), out var p) ? p : 0;
        var echoPort = int.TryParse(Environment.GetEnvironmentVariable("ATTOY_SSH_IT_ECHO_PORT"), out var e) ? e : 0;
        if (port == 0 || echoPort == 0) Assert.Inconclusive("set ATTOY_SSH_IT_PORT and ATTOY_SSH_IT_ECHO_PORT to run e2esshd forward integration");
        var knownHosts = Path.Combine(_dir, "known_hosts");
        await using var session = new TmdsSshSession(new SshConnectOptions
        {
            Host = "127.0.0.1", Port = port, User = "spike", Password = "secret",
            KnownHostsPath = knownHosts,
            HostKeyVerifier = (_, _) => ValueTask.FromResult(SshHostKeyDecision.TrustAndSave),
        });
        await session.ConnectAsync();
        using var manager = new ForwardManager();
        var localPort = FreePort();
        var localRule = new ForwardRule { Id = "fwd_local_it", Name = "local", HostId = _host.Id, Type = ForwardType.Local, BindPort = localPort, TargetHost = "echo.gop.test", TargetPort = echoPort };
        var info = await manager.StartAsync(localRule, session);
        Assert.AreEqual(ForwardState.Running, info.State);
        var reply = await EchoLineAsync(localPort, "hello");
        StringAssert.Contains(reply, "HELLO");
        await Task.Delay(50);
        Assert.IsGreaterThanOrEqualTo(1, manager.GetInfo(localRule.Id).Stats!.Accepted);
        Assert.IsGreaterThan(0, manager.GetInfo(localRule.Id).Stats!.BytesUp);
        manager.Stop(localRule.Id);
        Assert.AreEqual(ForwardState.Stopped, manager.GetInfo(localRule.Id).State);

        var socksPort = FreePort();
        var socksRule = new ForwardRule { Id = "fwd_socks_it", Name = "socks", HostId = _host.Id, Type = ForwardType.Socks5, BindAddress = "127.0.0.1", BindPort = socksPort };
        info = await manager.StartAsync(socksRule, session);
        Assert.AreEqual(ForwardState.Running, info.State);
        var socksReply = await SocksEchoAsync(socksPort, "echo.gop.test", echoPort, "socks");
        StringAssert.Contains(socksReply, "SOCKS");
        await Task.Delay(50);
        Assert.IsGreaterThan(0, manager.GetInfo(socksRule.Id).Stats!.BytesDown);
        manager.Stop(socksRule.Id);

        var remotePort = FreePort();
        var echoListener = new TcpListener(IPAddress.Loopback, 0);
        echoListener.Start();
        var localEchoPort = ((IPEndPoint)echoListener.LocalEndpoint).Port;
        using var cts = new CancellationTokenSource();
        var echoTask = Task.Run(async () =>
        {
            try
            {
                while (!cts.IsCancellationRequested)
                {
                    var client = await echoListener.AcceptTcpClientAsync(cts.Token);
                    _ = Task.Run(async () =>
                    {
                        using (client)
                        {
                            var stream = client.GetStream();
                            var buffer = new byte[512];
                            int n;
                            while ((n = await stream.ReadAsync(buffer, cts.Token)) > 0)
                            {
                                await stream.WriteAsync(buffer.AsMemory(0, n), cts.Token);
                                if (Encoding.UTF8.GetString(buffer, 0, n).Contains('\n')) break;
                            }
                        }
                    });
                }
            }
            catch (Exception) { }
        });
        var remoteRule = new ForwardRule { Id = "fwd_remote_it", Name = "remote", HostId = _host.Id, Type = ForwardType.Remote, BindAddress = "127.0.0.1", BindPort = remotePort, TargetHost = "127.0.0.1", TargetPort = localEchoPort };
        info = await manager.StartAsync(remoteRule, session);
        Assert.AreEqual(ForwardState.Running, info.State);
        var remoteReply = await EchoLineAsync(remotePort, "remote");
        StringAssert.Contains(remoteReply, "remote");
        await Task.Delay(50);
        Assert.IsGreaterThanOrEqualTo(1, manager.GetInfo(remoteRule.Id).Stats!.Accepted);
        Assert.IsGreaterThan(0, manager.GetInfo(remoteRule.Id).Stats!.BytesUp);
        manager.Stop(remoteRule.Id);
        cts.Cancel();
        echoListener.Stop();
        try { await echoTask; } catch (Exception) { }

        var httpPort = FreePort();
        var httpRule = new ForwardRule { Id = "fwd_http_it", Name = "http", HostId = _host.Id, Type = ForwardType.HttpConnect, BindAddress = "127.0.0.1", BindPort = httpPort };
        info = await manager.StartAsync(httpRule, session);
        Assert.AreEqual(ForwardState.Running, info.State);
        using (var client = new TcpClient())
        {
            await client.ConnectAsync(IPAddress.Loopback, httpPort);
            var stream = client.GetStream();
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"CONNECT echo.gop.test:{echoPort} HTTP/1.1\r\nHost: echo.gop.test\r\n\r\n"));
            var header = new byte[512];
            var n = await stream.ReadAsync(header);
            StringAssert.Contains(Encoding.ASCII.GetString(header, 0, n), "200 Connection Established");
            await stream.WriteAsync("hi-http\n"u8.ToArray());
            var replyBuf = new byte[64];
            var rn = await stream.ReadAsync(replyBuf);
            StringAssert.Contains(Encoding.UTF8.GetString(replyBuf, 0, rn), "HI-HTTP");
        }
        await Task.Delay(50);
        Assert.IsGreaterThanOrEqualTo(1, manager.GetInfo(httpRule.Id).Stats!.Accepted);
        Assert.IsGreaterThan(0, manager.GetInfo(httpRule.Id).Stats!.BytesUp);
        manager.Stop(httpRule.Id);
        Assert.AreEqual(ForwardState.Stopped, manager.GetInfo(httpRule.Id).State);
    }


    [TestMethod]
    public async Task Waiting_rule_starts_when_matching_ssh_session_connects_and_stops_on_close()
    {
        var port = int.TryParse(Environment.GetEnvironmentVariable("ATTOY_SSH_IT_PORT"), out var p) ? p : 0;
        var echoPort = int.TryParse(Environment.GetEnvironmentVariable("ATTOY_SSH_IT_ECHO_PORT"), out var e) ? e : 0;
        if (port == 0 || echoPort == 0) Assert.Inconclusive("set ATTOY_SSH_IT_PORT and ATTOY_SSH_IT_ECHO_PORT to run e2esshd forward integration");
        var bindPort = FreePort();
        var rule = _catalog.Add(new ForwardRule
        {
            Name = "auto-local", HostId = _host.Id, Type = ForwardType.Local,
            BindAddress = "127.0.0.1", BindPort = bindPort, TargetHost = "echo.gop.test", TargetPort = echoPort,
        });
        using var services = new AppServices(_store, new SettingsService(_store), _hosts, _dir);
        var vm = new MainWindowViewModel(services);
        try
        {
            vm.Forwards.MarkWaiting(rule.Id, "waiting");
            var options = new SshConnectOptions
            {
                Host = "127.0.0.1", Port = port, User = "spike", Password = "secret",
                KnownHostsPath = Path.Combine(_dir, "known_hosts_auto"),
                HostKeyVerifier = (_, _) => ValueTask.FromResult(SshHostKeyDecision.TrustAndSave),
            };
            var terminal = vm.Workspace.AddSshTab(_host, options);
            await terminal.StartAsync();
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (vm.Forwards.GetInfo(rule.Id).State != ForwardState.Running && DateTime.UtcNow < deadline)
                await Task.Delay(20);
            Assert.AreEqual(ForwardState.Running, vm.Forwards.GetInfo(rule.Id).State);
            var reply = await EchoLineAsync(bindPort, "auto");
            StringAssert.Contains(reply, "AUTO");
            vm.Workspace.CloseAll();
            Assert.AreEqual(ForwardState.Stopped, vm.Forwards.GetInfo(rule.Id).State);
        }
        finally
        {
            vm.Dispose();
        }
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static async Task<string> EchoLineAsync(int port, string payload)
    {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, port);
        var stream = tcp.GetStream();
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
        var stream = tcp.GetStream();
        await stream.WriteAsync(new byte[] { 5, 1, 0 });
        var greeting = new byte[2];
        await stream.ReadExactlyAsync(greeting);
        var hostBytes = Encoding.ASCII.GetBytes(host);
        var request = new List<byte> { 5, 1, 0, 3, (byte)hostBytes.Length };
        request.AddRange(hostBytes);
        request.Add((byte)(targetPort >> 8));
        request.Add((byte)(targetPort & 0xff));
        await stream.WriteAsync(request.ToArray());
        var header = new byte[4];
        await stream.ReadExactlyAsync(header);
        Assert.AreEqual(0, header[1]);
        var skip = header[3] switch { 1 => 6, 4 => 18, 3 => (await ReadOne(stream)) + 2 + 2, _ => throw new InvalidOperationException() };
        var rest = new byte[skip];
        await stream.ReadExactlyAsync(rest);
        await stream.WriteAsync(Encoding.UTF8.GetBytes(payload + "\n"));
        var buffer = new byte[512];
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var n = await stream.ReadAsync(buffer, cts.Token);
        return Encoding.UTF8.GetString(buffer, 0, n).Trim();
        static async Task<int> ReadOne(Stream s) { var b = new byte[1]; await s.ReadExactlyAsync(b); return b[0]; }
    }

}
