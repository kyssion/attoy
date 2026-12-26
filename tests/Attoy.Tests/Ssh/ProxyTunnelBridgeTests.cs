using System.Net;
using System.Net.Sockets;
using System.Text;
using Attoy.Protocols.Ssh;

namespace Attoy.Tests.Ssh;

[TestClass]
public sealed class ProxyTunnelBridgeTests
{
    [TestMethod]
    public async Task Http_connect_response_coalesced_with_target_banner_is_not_lost()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var proxyPort = ((IPEndPoint)listener.LocalEndpoint).Port;
        var proxyTask = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            var stream = client.GetStream();
            var header = new List<byte>();
            var one = new byte[1];
            while (header.Count < 32 * 1024 && await stream.ReadAsync(one) == 1)
            {
                header.Add(one[0]);
                if (header.Count >= 4 && header[^4] == (byte)'\r' && header[^3] == (byte)'\n' &&
                    header[^2] == (byte)'\r' && header[^1] == (byte)'\n')
                    break;
            }
            // A real proxy may coalesce its CONNECT response with the first bytes from
            // the target (for SSH, the server banner). The bridge must forward both.
            var combined = Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection Established\r\n\r\nSSH-2.0-attoy-test\r\n");
            await stream.WriteAsync(combined);
            var buffer = new byte[64];
            var read = await stream.ReadAsync(buffer);
            if (read > 0) await stream.WriteAsync(buffer.AsMemory(0, read));
        });

        try
        {
            using var bridge = ProxyTunnelBridge.Start(
                new SshOutboundProxy(SshProxyType.HttpConnect, "127.0.0.1", proxyPort, "u", "p"),
                "target.example", 22);
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, bridge.BoundPort);
            var stream = client.GetStream();
            var banner = new StringBuilder();
            var buffer = new byte[256];
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            while (!banner.ToString().Contains("SSH-2.0-attoy-test", StringComparison.Ordinal))
            {
                var read = await stream.ReadAsync(buffer, cts.Token);
                if (read <= 0) break;
                banner.Append(Encoding.ASCII.GetString(buffer, 0, read));
            }
            StringAssert.Contains(banner.ToString(), "SSH-2.0-attoy-test");
            await stream.WriteAsync("ping"u8.ToArray(), cts.Token);
            var echo = await stream.ReadAsync(buffer, cts.Token);
            Assert.AreEqual("ping", Encoding.ASCII.GetString(buffer, 0, echo));
        }
        finally
        {
            listener.Stop();
            await proxyTask.WaitAsync(TimeSpan.FromSeconds(3));
        }
    }
}
