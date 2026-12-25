using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.Protocols.Ssh;
using Attoy.Remote;

namespace Attoy.Tests.App;

/// <summary>Runs only with the e2esshd fixture env vars (ATTOY_SSH_IT_*).</summary>
[TestClass]
public sealed class MonitorIntegrationTests
{
    [TestMethod]
    public async Task Remote_stats_session_samples_cpu_memory_and_network_over_e2esshd()
    {
        var port = int.TryParse(Environment.GetEnvironmentVariable("ATTOY_SSH_IT_PORT"), out var p) ? p : 0;
        if (port == 0)
            Assert.Inconclusive("set ATTOY_SSH_IT_PORT to run e2esshd monitor integration test");
        var dir = Path.Combine(Path.GetTempPath(), "attoy-monitor-it-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            await using var session = new TmdsSshSession(new SshConnectOptions
            {
                Host = "127.0.0.1",
                Port = port,
                User = "spike",
                Password = "secret",
                KnownHostsPath = Path.Combine(dir, "known_hosts"),
                HostKeyVerifier = (_, _) => ValueTask.FromResult(SshHostKeyDecision.TrustAndSave),
            });
            await session.ConnectAsync();
            var runner = new SshRemoteCommandRunner(session);
            var stats = new RemoteStatsSession(runner, 2, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
            var first = new TaskCompletionSource<RemoteStatsSample>(TaskCreationOptions.RunContinuationsAsynchronously);
            stats.SampleReceived += sample => first.TrySetResult(sample);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var run = stats.RunAsync(cts.Token);
            var sample = await first.Task.WaitAsync(TimeSpan.FromSeconds(8));
            cts.Cancel();
            await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => run.WaitAsync(TimeSpan.FromSeconds(5)));

            Assert.AreEqual(37.5, sample.CpuPercent, 0.01);
            Assert.AreEqual(3UL * 1024 * 1024 * 1024, sample.MemoryUsedBytes);
            Assert.AreEqual(8UL * 1024 * 1024 * 1024, sample.MemoryTotalBytes);
            Assert.AreEqual(131072.0, sample.ReceiveBytesPerSecond, 1);
            Assert.AreEqual(65536.0, sample.SendBytesPerSecond, 1);
            Assert.IsGreaterThan(1.0, sample.UptimeSeconds);
            Assert.IsTrue(session.IsConnected, "cancelling the monitor channel must not drop the SSH session");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    [TestMethod]
    public void Workspace_monitor_panel_toggles_and_bounds_width()
    {
        var workspace = new TerminalWorkspaceViewModel();
        Assert.IsFalse(workspace.IsMonitorPanelOpen);
        workspace.ToggleMonitorPanelCommand.Execute(null);
        Assert.IsTrue(workspace.IsMonitorPanelOpen);
        Assert.AreEqual("未选择 SSH 会话", workspace.MonitorPanel.TargetLabel);
        workspace.MonitorPanelWidth = 100;
        Assert.AreEqual(260, workspace.MonitorPanelWidth);
        workspace.WiderMonitorPanelCommand.Execute(null);
        Assert.AreEqual(300, workspace.MonitorPanelWidth);
        workspace.CloseMonitorPanelCommand.Execute(null);
        Assert.IsFalse(workspace.IsMonitorPanelOpen);
        workspace.MonitorPanel.Dispose();
    }
}
