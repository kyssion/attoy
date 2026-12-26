using System.Net;
using System.Net.Sockets;
using System.Text;
using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.Core.Hosts;
using Attoy.Core.Proxies;
using Attoy.Core.Settings;
using Attoy.Infrastructure.Storage;
using Attoy.Protocols.Ssh;
using Attoy.Security;

namespace Attoy.Tests.App;

[TestClass]
public sealed class JumpAndProxyTests
{
    private string _dir = null!;
    private ConfigStore _store = null!;
    private SettingsService _settings = null!;
    private HostCatalog _hosts = null!;
    private JumpRouteCatalog _routes = null!;
    private ProxyProfileCatalog _proxies = null!;
    private VaultStore? _vault = null;
    private AppServices _services = null!;
    private Host _hostA = null!;
    private Host _hostB = null!;
    private Host _hostC = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-m5-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _store = ConfigStore.Open(Path.Combine(_dir, "config.db"));
        _settings = new SettingsService(_store);
        _hosts = new HostCatalog(_store);
        _routes = new JumpRouteCatalog(_store);
        _proxies = new ProxyProfileCatalog(_store);
        _vault = VaultStore.OpenOrCreate(Path.Combine(_dir, "vault.json"), new MemoryKeyStore());
        _services = new AppServices(_store, _settings, _hosts, _dir, _vault);
        _hostA = _hosts.Add(new Host { Label = "A", Address = "10.0.0.1", Port = 22, User = "a" });
        _hostB = _hosts.Add(new Host { Label = "B", Address = "10.0.0.2", Port = 22, User = "b" });
        _hostC = _hosts.Add(new Host { Label = "C", Address = "10.0.0.3", Port = 22, User = "c" });
    }

    [TestCleanup]
    public void Cleanup()
    {
        _services.Dispose();
        _store.Dispose();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public void Jump_route_and_proxy_catalog_validate_and_persist()
    {
        var route = _routes.Add(new JumpRoute { Name = " chain ", HostIds = [_hostB.Id, _hostC.Id] });
        StringAssert.StartsWith(route.Id, "jump_");
        Assert.AreEqual("chain", route.Name);
        Assert.HasCount(1, _routes.List());
        Assert.ThrowsExactly<ProxyValidationException>(() => _routes.Add(new JumpRoute { Name = "empty" }));
        var deduped = _routes.Add(new JumpRoute { Name = "dupe", HostIds = [_hostB.Id, _hostB.Id] });
        Assert.HasCount(1, deduped.HostIds);

        var profile = _proxies.Add(new ProxyProfile { Name = " corp ", Type = ProxyType.Socks5, Address = "proxy.local", Port = 1080, Username = "u" });
        StringAssert.StartsWith(profile.Id, "proxy_");
        Assert.AreEqual("corp", profile.Name);
        Assert.HasCount(1, _proxies.List());
        Assert.ThrowsExactly<ProxyValidationException>(() => _proxies.Add(new ProxyProfile { Name = "bad", Address = "x", Port = 0 }));
    }

    [TestMethod]
    public void Planner_builds_multi_hop_chain_from_named_route_and_host_credentials()
    {
        _vault!.SetSecret(HostCredentialSecret.VaultName(_hostB.Id), HostCredentialSecret.Serialize(new HostCredentialSecret("hop-b-pass", null)));
        var route = _routes.Add(new JumpRoute { Name = "chain", HostIds = [_hostB.Id, _hostC.Id] });
        var host = _hosts.Add(new Host { Label = "final", Address = "10.0.0.9", Port = 2222, User = "f", JumpHostId = route.Id });
        var planner = new SshConnectionPlanner(_services);
        var options = planner.Plan(host, new SshConnectionCredentials("final-pass", null, null, false));
        Assert.AreEqual("10.0.0.9", options.Host);
        Assert.HasCount(2, options.JumpHops);
        Assert.AreEqual("10.0.0.2", options.JumpHops[0].Host);
        Assert.AreEqual("hop-b-pass", options.JumpHops[0].Password);
        Assert.IsFalse(options.JumpHops[0].UseAgent);
        Assert.AreEqual("10.0.0.3", options.JumpHops[1].Host);
        Assert.AreEqual("c", options.JumpHops[1].User);

        // A single host id also works as a one-hop jump reference.
        var single = planner.Plan(host with { JumpHostId = _hostB.Id }, new SshConnectionCredentials(null, null, null, true));
        Assert.HasCount(1, single.JumpHops);
        Assert.AreEqual(_hostB.Id, _hosts.Get(_hostB.Id)!.Id);
    }

    [TestMethod]
    public void Planner_rejects_missing_jump_and_cycles()
    {
        var planner = new SshConnectionPlanner(_services);
        var missing = _hostA with { Id = "host_custom", JumpHostId = "nope" };
        Assert.ThrowsExactly<InvalidOperationException>(() => planner.Plan(missing, new SshConnectionCredentials(null, null, null, true)));
        Assert.ThrowsExactly<InvalidOperationException>(() => planner.Plan(_hostA with { JumpHostId = _hostA.Id }, new SshConnectionCredentials(null, null, null, true)));
        var route = _routes.Add(new JumpRoute { Name = "cycle", HostIds = [_hostA.Id, _hostB.Id] });
        var cyclic = _hosts.Add(new Host { Label = "cycle-final", Address = "10.0.0.10", Port = 22, User = "x", JumpHostId = route.Id });
        _hosts.Update(_hostA with { JumpHostId = route.Id }, _hosts.GetRevision(_hostA.Id)!);
        Assert.ThrowsExactly<InvalidOperationException>(() => planner.Plan(cyclic, new SshConnectionCredentials(null, null, null, true)));
    }

    [TestMethod]
    public void Planner_resolves_per_host_global_direct_proxy_and_proxy_command()
    {
        var profile = _proxies.Add(new ProxyProfile { Name = "socks", Type = ProxyType.Socks5, Address = "proxy.local", Port = 1080, Username = "alice" });
        _vault!.SetSecret(ProxyCredentialSecret.VaultName(profile.Id), ProxyCredentialSecret.Serialize(new ProxyCredentialSecret("pw")));
        var planner = new SshConnectionPlanner(_services);

        var directHost = _hosts.Add(new Host { Label = "p1", Address = "10.0.1.1", Port = 22, User = "u", ProxyProfileId = profile.Id, ProxyCommand = "nc %h %p" });
        var options = planner.Plan(directHost, new SshConnectionCredentials(null, null, null, true));
        Assert.IsNotNull(options.OutboundProxy);
        Assert.AreEqual(SshProxyType.Socks5, options.OutboundProxy!.Type);
        Assert.AreEqual("proxy.local", options.OutboundProxy.Host);
        Assert.AreEqual("alice", options.OutboundProxy.Username);
        Assert.AreEqual("pw", options.OutboundProxy.Password);
        Assert.AreEqual("nc %h %p", options.ProxyCommand);

        var forcedDirect = planner.Plan(directHost with { ProxyProfileId = "direct" }, new SshConnectionCredentials(null, null, null, true));
        Assert.IsNull(forcedDirect.OutboundProxy);

        var inherit = _hosts.Add(new Host { Label = "p2", Address = "10.0.1.2", Port = 22, User = "u" });
        _settings.Set("outbound_proxy_profile", profile.Id);
        var inherited = planner.Plan(inherit, new SshConnectionCredentials(null, null, null, true));
        Assert.IsNotNull(inherited.OutboundProxy);

        Assert.ThrowsExactly<InvalidOperationException>(() =>
            planner.Plan(inherit with { Id = "host_missing_proxy", ProxyProfileId = "missing" }, new SshConnectionCredentials(null, null, null, true)));
    }

    [TestMethod]
    public async Task Proxy_tunnel_bridge_handles_http_connect_and_socks5_with_auth()
    {
        var http = await FakeProxy.StartAsync(http: true, "u", "p");
        try
        {
            using var bridge = ProxyTunnelBridge.Start(new SshOutboundProxy(SshProxyType.HttpConnect, "127.0.0.1", http.Port, "u", "p"), "target.example", 443);
            var echoed = await RoundTripAsync(bridge.BoundPort, "hello-http");
            Assert.AreEqual("hello-http", echoed);
            StringAssert.Contains(http.LastHeader, "CONNECT target.example:443 HTTP/1.1");
            StringAssert.Contains(http.LastHeader, "Proxy-Authorization: Basic");
        }
        finally { http.Dispose(); }

        var socks = await FakeProxy.StartAsync(http: false, "u", "p");
        try
        {
            using var bridge = ProxyTunnelBridge.Start(new SshOutboundProxy(SshProxyType.Socks5, "127.0.0.1", socks.Port, "u", "p"), "target.example", 443);
            var echoed = await RoundTripAsync(bridge.BoundPort, "hello-socks");
            Assert.AreEqual("hello-socks", echoed);
            Assert.AreEqual("target.example", socks.LastSocksHost);
            Assert.AreEqual(443, socks.LastSocksPort);
        }
        finally { socks.Dispose(); }
    }

    [TestMethod]
    public async Task Process_proxy_bridge_expands_safely_and_tunnels_stdio()
    {
        StringAssert.Contains(ProcessProxyBridge.ExpandCommand("nc %h %p -l %r %%", "host.example", "2222", "alice"), "nc host.example 2222 -l alice %");
        Assert.ThrowsExactly<ArgumentException>(() => ProcessProxyBridge.ExpandCommand("nc %h %p", "-bad", "22", "u"));
        Assert.ThrowsExactly<ArgumentException>(() => ProcessProxyBridge.ExpandCommand("nc %h %p", "host", "22", "-bad"));
        Assert.ThrowsExactly<ArgumentException>(() => ProcessProxyBridge.ExpandCommand("nc %h %p", "bad host", "22", "u"));
        if (OperatingSystem.IsWindows()) Assert.Inconclusive("stdio echo proxy test uses /bin/sh cat");
        using var bridge = ProcessProxyBridge.Start("cat", "ignored", 22, "u");
        Assert.AreEqual("proxy-echo", await RoundTripAsync(bridge.BoundPort, "proxy-echo"));
    }

    [TestMethod]
    public void Proxy_profiles_page_saves_password_in_vault_and_jump_page_cruds()
    {
        var vm = new ProxyProfilesPageViewModel(_proxies, _vault);
        vm.BeginNewCommand.Execute(null);
        vm.Name = "corp";
        vm.SelectedType = vm.TypeOptions.First(option => option.Value == ProxyType.HttpConnect);
        vm.Address = "proxy.example";
        vm.PortText = "8080";
        vm.Username = "alice";
        vm.Password = "s3cret";
        vm.SaveCommand.Execute(null);
        Assert.IsFalse(vm.HasError, vm.ErrorMessage);
        Assert.HasCount(1, vm.Profiles);
        Assert.AreEqual("HTTP CONNECT · proxy.example:8080", vm.Profiles[0].Summary);
        var saved = _proxies.List()[0];
        var stored = ProxyCredentialSecret.TryParse(_vault!.GetSecret(ProxyCredentialSecret.VaultName(saved.Id)));
        Assert.AreEqual("s3cret", stored?.Password);
        vm.SelectedProfile = vm.Profiles[0];
        Assert.AreEqual("s3cret", vm.Password);
        vm.RequestDeleteCommand.Execute(null);
        vm.ConfirmDeleteCommand.Execute(null);
        Assert.IsEmpty(vm.Profiles);
        Assert.IsFalse(_vault.HasSecret(ProxyCredentialSecret.VaultName(saved.Id)));

        var jump = new JumpRoutesPageViewModel(_routes, _hosts);
        jump.BeginNewCommand.Execute(null);
        jump.Name = "my-chain";
        jump.HostChoices.First(choice => choice.Id == _hostA.Id).IsSelected = true;
        jump.HostChoices.First(choice => choice.Id == _hostB.Id).IsSelected = true;
        jump.SaveCommand.Execute(null);
        Assert.IsFalse(jump.HasError, jump.ErrorMessage);
        Assert.HasCount(1, jump.Routes);
        StringAssert.Contains(jump.Routes[0].Summary, "A");
        StringAssert.Contains(jump.Routes[0].Summary, "B");
        jump.BeginNewCommand.Execute(null);
        jump.Name = "empty";
        jump.SaveCommand.Execute(null);
        Assert.IsTrue(jump.HasError);
        StringAssert.Contains(jump.ErrorMessage, "至少");
    }

    [TestMethod]
    public async Task Jump_chain_connects_through_e2esshd_hop_when_fixture_available()
    {
        var port = int.TryParse(Environment.GetEnvironmentVariable("ATTOY_SSH_IT_PORT"), out var p) ? p : 0;
        var jumpPort = int.TryParse(Environment.GetEnvironmentVariable("ATTOY_SSH_IT_JUMP_PORT"), out var jp) ? jp : 0;
        if (port == 0 || jumpPort == 0)
            Assert.Inconclusive("set ATTOY_SSH_IT_PORT and ATTOY_SSH_IT_JUMP_PORT to run e2esshd jump chain test");
        var knownHosts = Path.Combine(_dir, "known_hosts_jump");
        var hop = new SshConnectOptions
        {
            Host = "127.0.0.1", Port = port, User = "spike", Password = "secret",
            KnownHostsPath = knownHosts,
            HostKeyVerifier = (_, _) => ValueTask.FromResult(SshHostKeyDecision.TrustAndSave),
        };
        var final = new SshConnectOptions
        {
            Host = "127.0.0.1", Port = jumpPort, User = "spike", Password = "secret",
            KnownHostsPath = knownHosts,
            HostKeyVerifier = (_, _) => ValueTask.FromResult(SshHostKeyDecision.TrustAndSave),
            JumpHops = [hop],
        };
        await using var session = new TmdsSshSession(final);
        await session.ConnectAsync();
        Assert.IsTrue(session.IsConnected);
        await using var shell = await session.OpenShellAsync(new SshShellRequest { Columns = 80, Rows = 24 });
        await shell.WriteAsync(Encoding.UTF8.GetBytes("echo ATTOY_JUMP_$((1+1))\n"));
        var output = new StringBuilder();
        var buffer = new byte[2048];
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while (!output.ToString().Contains("ATTOY_JUMP_2"))
        {
            var read = await shell.ReadAsync(buffer, cts.Token);
            if (read <= 0) break;
            output.Append(Encoding.UTF8.GetString(buffer, 0, read));
        }
        StringAssert.Contains(output.ToString(), "ATTOY_JUMP_2");
    }


    [TestMethod]
    public void Jump_page_applies_route_to_hosts_and_clears_when_unchecked()
    {
        var vm = new JumpRoutesPageViewModel(_routes, _hosts);
        vm.BeginNewCommand.Execute(null);
        vm.Name = "applied-chain";
        vm.HostChoices.First(choice => choice.Id == _hostB.Id).IsSelected = true;
        vm.ApplyHostChoices.First(choice => choice.Id == _hostC.Id).IsSelected = true;
        vm.SaveCommand.Execute(null);
        Assert.IsFalse(vm.HasError, vm.ErrorMessage);
        var saved = _routes.List().Single();
        Assert.AreEqual(saved.Id, _hosts.Get(_hostC.Id)!.JumpHostId);

        vm.SelectedRoute = vm.Routes[0];
        vm.ApplyHostChoices.First(choice => choice.Id == _hostC.Id).IsSelected = false;
        vm.SaveCommand.Execute(null);
        Assert.IsFalse(vm.HasError, vm.ErrorMessage);
        Assert.IsNull(_hosts.Get(_hostC.Id)!.JumpHostId);
    }

    [TestMethod]
    public void Proxy_page_sets_global_default_and_clears_it_on_delete()
    {
        var settings = new SettingsService(_store);
        var vm = new ProxyProfilesPageViewModel(_proxies, _vault, settings);
        vm.BeginNewCommand.Execute(null);
        vm.Name = "global-socks";
        vm.Address = "127.0.0.1";
        vm.PortText = "1080";
        vm.SaveCommand.Execute(null);
        Assert.IsFalse(vm.HasError, vm.ErrorMessage);
        var profile = _proxies.List().Single();
        Assert.IsTrue(vm.GlobalProxyOptions.Any(option => option.Value == profile.Id));
        vm.SelectedGlobalProxy = vm.GlobalProxyOptions.First(option => option.Value == profile.Id);
        Assert.AreEqual(profile.Id, settings.GetString("outbound_proxy_profile"));
        StringAssert.Contains(vm.StatusMessage, "全局默认代理");

        vm.SelectedProfile = vm.Profiles[0];
        vm.RequestDeleteCommand.Execute(null);
        vm.ConfirmDeleteCommand.Execute(null);
        Assert.AreEqual(string.Empty, settings.GetString("outbound_proxy_profile"));
        Assert.AreEqual(string.Empty, vm.SelectedGlobalProxy.Value);
    }

    [TestMethod]
    public async Task Jump_chain_with_two_hops_works_through_e2esshd_fixture()
    {
        var port = int.TryParse(Environment.GetEnvironmentVariable("ATTOY_SSH_IT_PORT"), out var p) ? p : 0;
        var jumpPort = int.TryParse(Environment.GetEnvironmentVariable("ATTOY_SSH_IT_JUMP_PORT"), out var jp) ? jp : 0;
        var jump2Port = int.TryParse(Environment.GetEnvironmentVariable("ATTOY_SSH_IT_JUMP2_PORT"), out var jp2) ? jp2 : 0;
        if (port == 0 || jumpPort == 0 || jump2Port == 0)
            Assert.Inconclusive("set ATTOY_SSH_IT_PORT, ATTOY_SSH_IT_JUMP_PORT and ATTOY_SSH_IT_JUMP2_PORT");
        var knownHosts = Path.Combine(_dir, "known_hosts_jump2");
        SshConnectOptions Hop(int hopPort) => new()
        {
            Host = "127.0.0.1", Port = hopPort, User = "spike", Password = "secret",
            KnownHostsPath = knownHosts,
            HostKeyVerifier = (_, _) => ValueTask.FromResult(SshHostKeyDecision.TrustAndSave),
        };
        var final = new SshConnectOptions
        {
            Host = "127.0.0.1", Port = jumpPort, User = "spike", Password = "secret",
            KnownHostsPath = knownHosts,
            HostKeyVerifier = (_, _) => ValueTask.FromResult(SshHostKeyDecision.TrustAndSave),
            JumpHops = [Hop(jump2Port), Hop(port)],
        };
        await using var session = new TmdsSshSession(final);
        await session.ConnectAsync();
        Assert.IsTrue(session.IsConnected);
        await using var shell = await session.OpenShellAsync(new SshShellRequest { Columns = 80, Rows = 24 });
        await shell.WriteAsync(Encoding.UTF8.GetBytes("echo ATTOY_TWO_HOPS_$((2+2))\n"));
        var output = new StringBuilder();
        var buffer = new byte[2048];
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while (!output.ToString().Contains("ATTOY_TWO_HOPS_4"))
        {
            var read = await shell.ReadAsync(buffer, cts.Token);
            if (read <= 0) break;
            output.Append(Encoding.UTF8.GetString(buffer, 0, read));
        }
        StringAssert.Contains(output.ToString(), "ATTOY_TWO_HOPS_4");
    }

    [TestMethod]
    public async Task Proxy_command_and_outbound_http_socks_proxies_reach_e2esshd()
    {
        var port = int.TryParse(Environment.GetEnvironmentVariable("ATTOY_SSH_IT_PORT"), out var p) ? p : 0;
        if (port == 0) Assert.Inconclusive("set ATTOY_SSH_IT_PORT to run proxy SSH integration");
        var knownHosts = Path.Combine(_dir, "known_hosts_proxy");
        SshHostKeyVerifier verifier = (_, _) => ValueTask.FromResult(SshHostKeyDecision.TrustAndSave);

        if (!OperatingSystem.IsWindows() && File.Exists("/usr/bin/nc"))
        {
            await using var ncSession = new TmdsSshSession(new SshConnectOptions
            {
                Host = "127.0.0.1", Port = port, User = "spike", Password = "secret",
                KnownHostsPath = knownHosts, HostKeyVerifier = verifier,
                ProxyCommand = "nc %h %p",
            });
            await ncSession.ConnectAsync();
            await AssertShellEchoAsync(ncSession, "NC");
            await ncSession.DisposeAsync();
            File.Delete(knownHosts);
        }

        using var httpProxy = RelayProxy.Start(http: true);
        await using (var httpSession = new TmdsSshSession(new SshConnectOptions
        {
            Host = "127.0.0.1", Port = port, User = "spike", Password = "secret",
            KnownHostsPath = knownHosts, HostKeyVerifier = verifier,
            OutboundProxy = new SshOutboundProxy(SshProxyType.HttpConnect, "127.0.0.1", httpProxy.Port, "u", "p"),
        }))
        {
            await httpSession.ConnectAsync();
            await AssertShellEchoAsync(httpSession, "HTTP");
            await httpSession.DisposeAsync();
            File.Delete(knownHosts);
        }

        using var socksProxy = RelayProxy.Start(http: false);
        await using (var socksSession = new TmdsSshSession(new SshConnectOptions
        {
            Host = "127.0.0.1", Port = port, User = "spike", Password = "secret",
            KnownHostsPath = knownHosts, HostKeyVerifier = verifier,
            OutboundProxy = new SshOutboundProxy(SshProxyType.Socks5, "127.0.0.1", socksProxy.Port, "u", "p"),
        }))
        {
            await socksSession.ConnectAsync();
            await AssertShellEchoAsync(socksSession, "SOCKS");
        }
    }

    private static async Task AssertShellEchoAsync(ISshSession session, string marker)
    {
        await using var shell = await session.OpenShellAsync(new SshShellRequest { Columns = 80, Rows = 24 });
        await shell.WriteAsync(Encoding.UTF8.GetBytes($"echo ATTOY_LIVE_{marker}_$((1+1))\n"));
        var output = new StringBuilder();
        var buffer = new byte[2048];
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while (!output.ToString().Contains($"ATTOY_LIVE_{marker}_2"))
        {
            var read = await shell.ReadAsync(buffer, cts.Token);
            if (read <= 0) break;
            output.Append(Encoding.UTF8.GetString(buffer, 0, read));
        }
        StringAssert.Contains(output.ToString(), $"ATTOY_LIVE_{marker}_2");
    }

    private sealed class RelayProxy : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly bool _http;
        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
        private RelayProxy(bool http)
        {
            _http = http;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            _ = Task.Run(AcceptAsync);
        }
        public static RelayProxy Start(bool http) => new(http);
        private async Task AcceptAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(_cts.Token); }
                catch (Exception) { break; }
                _ = Task.Run(() => HandleAsync(client));
            }
        }
        private async Task HandleAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    var stream = client.GetStream();
                    string host;
                    int targetPort;
                    if (_http)
                    {
                        var header = await ReadHeadersAsync(stream);
                        var line = header.Split("\r\n")[0];
                        var parts = line.Split(' ');
                        if (parts.Length < 2 || parts[0] != "CONNECT") { await stream.WriteAsync("HTTP/1.1 405 Method Not Allowed\r\n\r\n"u8.ToArray()); return; }
                        var colon = parts[1].LastIndexOf(':');
                        host = parts[1][..colon];
                        targetPort = int.Parse(parts[1][(colon + 1)..]);
                        var expected = Convert.ToBase64String(Encoding.UTF8.GetBytes("u:p"));
                        if (!header.Contains("Proxy-Authorization: Basic " + expected, StringComparison.Ordinal))
                        {
                            await stream.WriteAsync("HTTP/1.1 407 Proxy Authentication Required\r\n\r\n"u8.ToArray());
                            return;
                        }
                    }
                    else
                    {
                        var greeting = await ReadExactAsync(stream, 2);
                        await ReadExactAsync(stream, greeting[1]);
                        await stream.WriteAsync(new byte[] { 5, 2 }, _cts.Token);
                        var authHead = await ReadExactAsync(stream, 2);
                        var user = Encoding.UTF8.GetString(await ReadExactAsync(stream, authHead[1]));
                        var passLen = (await ReadExactAsync(stream, 1))[0];
                        var pass = Encoding.UTF8.GetString(await ReadExactAsync(stream, passLen));
                        if (user != "u" || pass != "p") { await stream.WriteAsync(new byte[] { 1, 1 }, _cts.Token); return; }
                        await stream.WriteAsync(new byte[] { 1, 0 }, _cts.Token);
                        var head = await ReadExactAsync(stream, 4);
                        if (head[3] != 3) { await stream.WriteAsync(new byte[] { 5, 8, 0, 1, 0, 0, 0, 0, 0, 0 }, _cts.Token); return; }
                        var len = (await ReadExactAsync(stream, 1))[0];
                        host = Encoding.UTF8.GetString(await ReadExactAsync(stream, len));
                        var portBytes = await ReadExactAsync(stream, 2);
                        targetPort = (portBytes[0] << 8) | portBytes[1];
                    }
                    using var upstream = new TcpClient();
                    await upstream.ConnectAsync(host, targetPort, _cts.Token);
                    if (_http)
                        await stream.WriteAsync("HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray(), _cts.Token);
                    else
                        await stream.WriteAsync(new byte[] { 5, 0, 0, 1, 127, 0, 0, 1, 0, 0 }, _cts.Token);
                    var up = upstream.GetStream();
                    var a = stream.CopyToAsync(up, _cts.Token);
                    var b = up.CopyToAsync(stream, _cts.Token);
                    await Task.WhenAny(a, b);
                }
                catch (Exception) { }
            }
        }
        private static async Task<string> ReadHeadersAsync(Stream stream)
        {
            var bytes = new List<byte>();
            var buf = new byte[1];
            while (bytes.Count < 32 * 1024 && await stream.ReadAsync(buf) == 1)
            {
                bytes.Add(buf[0]);
                if (bytes.Count >= 4 && bytes[^4] == (byte)'\r' && bytes[^3] == (byte)'\n' && bytes[^2] == (byte)'\r' && bytes[^1] == (byte)'\n')
                    break;
            }
            return Encoding.ASCII.GetString(bytes.ToArray());
        }
        private static async Task<byte[]> ReadExactAsync(Stream stream, int count)
        {
            var result = new byte[count];
            var offset = 0;
            while (offset < count)
            {
                var read = await stream.ReadAsync(result.AsMemory(offset, count - offset));
                if (read <= 0) throw new IOException("closed");
                offset += read;
            }
            return result;
        }
        public void Dispose()
        {
            _cts.Cancel();
            _listener.Stop();
            _cts.Dispose();
        }
    }

    private static async Task<string> RoundTripAsync(int port, string text)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port);
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.UTF8.GetBytes(text));
        var buffer = new byte[256];
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var read = await stream.ReadAsync(buffer, cts.Token);
        return Encoding.UTF8.GetString(buffer, 0, read);
    }

    private sealed class FakeProxy : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly bool _http;
        private readonly string _user;
        private readonly string _pass;
        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
        public string LastHeader { get; private set; } = string.Empty;
        public string LastSocksHost { get; private set; } = string.Empty;
        public int LastSocksPort { get; private set; }

        private FakeProxy(bool http, string user, string pass)
        {
            _http = http;
            _user = user;
            _pass = pass;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            _ = Task.Run(AcceptAsync);
        }

        public static Task<FakeProxy> StartAsync(bool http, string user, string pass) => Task.FromResult(new FakeProxy(http, user, pass));

        private async Task AcceptAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(_cts.Token); }
                catch (Exception) { break; }
                _ = Task.Run(() => HandleAsync(client));
            }
        }

        private async Task HandleAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    var stream = client.GetStream();
                    if (_http)
                    {
                        var buffer = new byte[4096];
                        var read = await stream.ReadAsync(buffer, _cts.Token);
                        LastHeader = Encoding.ASCII.GetString(buffer, 0, read);
                        await stream.WriteAsync("HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray(), _cts.Token);
                    }
                    else
                    {
                        var greeting = await ReadExactAsync(stream, 2);
                        var methods = await ReadExactAsync(stream, greeting[1]);
                        var supportsAuth = methods.Contains((byte)0x02);
                        await stream.WriteAsync(new byte[] { 0x05, supportsAuth ? (byte)0x02 : (byte)0x00 }, _cts.Token);
                        if (supportsAuth)
                        {
                            var authHead = await ReadExactAsync(stream, 2);
                            var user = Encoding.UTF8.GetString(await ReadExactAsync(stream, authHead[1]));
                            var passLen = (await ReadExactAsync(stream, 1))[0];
                            var pass = Encoding.UTF8.GetString(await ReadExactAsync(stream, passLen));
                            if (user != _user || pass != _pass)
                            {
                                await stream.WriteAsync(new byte[] { 0x01, 0x01 }, _cts.Token);
                                return;
                            }
                            await stream.WriteAsync(new byte[] { 0x01, 0x00 }, _cts.Token);
                        }
                        var request = await ReadExactAsync(stream, 5);
                        var len = request[4];
                        LastSocksHost = Encoding.UTF8.GetString(await ReadExactAsync(stream, len));
                        var portBytes = await ReadExactAsync(stream, 2);
                        LastSocksPort = (portBytes[0] << 8) | portBytes[1];
                        await stream.WriteAsync(new byte[] { 0x05, 0x00, 0x00, 0x01, 127, 0, 0, 1, 0, 0 }, _cts.Token);
                    }
                    var data = new byte[1024];
                    int n;
                    while ((n = await stream.ReadAsync(data, _cts.Token)) > 0)
                        await stream.WriteAsync(data.AsMemory(0, n), _cts.Token);
                }
                catch (Exception) { }
            }
        }

        private static async Task<byte[]> ReadExactAsync(Stream stream, int count)
        {
            var result = new byte[count];
            var offset = 0;
            while (offset < count)
            {
                var read = await stream.ReadAsync(result.AsMemory(offset, count - offset));
                if (read <= 0) throw new IOException("closed");
                offset += read;
            }
            return result;
        }

        public void Dispose()
        {
            _cts.Cancel();
            _listener.Stop();
            _cts.Dispose();
        }
    }

    [TestMethod]
    public async Task Proxy_profile_test_connection_reports_reachable_and_unreachable()
    {
        var dir = Path.Combine(Path.GetTempPath(), "attoy-m5-proxy-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            using var store = ConfigStore.Open(Path.Combine(dir, "config.db"));
            var catalog = new ProxyProfileCatalog(store);
            var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            listener.Start();
            var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
            var acceptTask = listener.AcceptTcpClientAsync();
            var vm = new ProxyProfilesPageViewModel(catalog);
            vm.BeginNewCommand.Execute(null);
            vm.Name = "local-proxy";
            vm.Address = "127.0.0.1";
            vm.PortText = port.ToString();
            await vm.TestConnectionCommand.ExecuteAsync(null);
            StringAssert.Contains(vm.StatusMessage, "可连接");
            using (var accepted = await acceptTask.WaitAsync(TimeSpan.FromSeconds(2))) { }
            listener.Stop();

            vm.PortText = "1";
            await vm.TestConnectionCommand.ExecuteAsync(null);
            StringAssert.Contains(vm.StatusMessage, "失败");
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

}
