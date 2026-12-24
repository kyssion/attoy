using System.Net;
using System.Net.Sockets;
using System.Text;
using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.Core.Forwards;
using Attoy.Core.Hosts;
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
}
