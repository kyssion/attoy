using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.Protocols.Ssh;
using Attoy.Remote;

namespace Attoy.Tests.App;

/// <summary>Runs only with the e2esshd fixture env vars (ATTOY_SSH_IT_*).</summary>
[TestClass]
public sealed class ProcessIntegrationTests
{
    private static async Task<(TmdsSshSession Session, string Dir)> ConnectAsync()
    {
        var port = int.TryParse(Environment.GetEnvironmentVariable("ATTOY_SSH_IT_PORT"), out var p) ? p : 0;
        if (port == 0) Assert.Inconclusive("set ATTOY_SSH_IT_PORT to run e2esshd process integration test");
        var dir = Path.Combine(Path.GetTempPath(), "attoy-process-it-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var session = new TmdsSshSession(new SshConnectOptions
        {
            Host = "127.0.0.1",
            Port = port,
            User = "spike",
            Password = "secret",
            KnownHostsPath = Path.Combine(dir, "known_hosts"),
            HostKeyVerifier = (_, _) => ValueTask.FromResult(SshHostKeyDecision.TrustAndSave),
        });
        await session.ConnectAsync();
        return (session, dir);
    }

    [TestMethod]
    public async Task Process_client_lists_signals_renices_and_reports_failures_over_e2esshd()
    {
        var (session, dir) = await ConnectAsync();
        try
        {
            await using (session)
            {
                var executor = new SshRemoteCommandExecutor(session);
                var client = new RemoteProcessClient(executor);
                var list = await client.ListProcessesAsync();
                Assert.HasCount(2, list);
                var sshd = list.Single(p => p.Pid == 1234);
                Assert.AreEqual(1, sshd.ParentPid);
                Assert.AreEqual("root", sshd.User);
                Assert.AreEqual("S", sshd.State);
                Assert.AreEqual(1.5, sshd.CpuPercent, 0.001);
                Assert.AreEqual(0.5, sshd.MemoryPercent, 0.001);
                Assert.AreEqual(2048UL * 1024, sshd.ResidentBytes);
                Assert.AreEqual("/usr/sbin/sshd -D", sshd.Command);
                var app = list.Single(p => p.Pid == 2345);
                Assert.AreEqual(1234, app.ParentPid);
                Assert.AreEqual("deploy", app.User);
                Assert.AreEqual(25.0, app.CpuPercent, 0.001);
                StringAssert.Contains(app.Command, "--port 8080");

                Assert.AreEqual("成功", await client.SignalAsync(1234, RemoteProcessSignal.Terminate));
                Assert.AreEqual("成功", await client.ReniceAsync(2345, 5));
                var failed = await Assert.ThrowsExactlyAsync<RemoteProcessException>(
                    () => client.SignalAsync(9999, RemoteProcessSignal.Kill));
                Assert.AreEqual(RemoteProcessErrorKind.Failed, failed.Kind);
                StringAssert.Contains(failed.Message, "permission denied");
                Assert.IsTrue(session.IsConnected, "process tools must not drop the SSH session");
            }
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    [TestMethod]
    public async Task Process_viewmodel_refreshes_and_confirms_actions_over_e2esshd()
    {
        var (session, dir) = await ConnectAsync();
        try
        {
            await using (session)
            using (var vm = new RemoteProcessesViewModel(new SshRemoteCommandExecutor(session), "e2e · spike@127.0.0.1", action => action()))
            {
                await vm.RefreshCommand.ExecuteAsync(null);
                Assert.IsFalse(vm.HasError, vm.ErrorMessage);
                Assert.HasCount(2, vm.Processes);
                Assert.AreEqual(2345, vm.SelectedProcess!.Process.Pid);
                vm.SelectedProcess = vm.Processes.First(p => p.Process.Pid == 1234);
                vm.RequestTerminateCommand.Execute(null);
                Assert.IsTrue(vm.IsConfirming);
                await vm.ConfirmActionCommand.ExecuteAsync(null);
                Assert.IsFalse(vm.HasError, vm.ErrorMessage);
                Assert.IsFalse(vm.IsConfirming);
                StringAssert.Contains(vm.StatusMessage, "已执行");
                Assert.HasCount(2, vm.Processes);

                vm.SelectedProcess = vm.Processes.First(p => p.Process.Pid == 2345);
                vm.NiceInput = "7";
                vm.RequestReniceCommand.Execute(null);
                await vm.ConfirmActionCommand.ExecuteAsync(null);
                Assert.IsFalse(vm.HasError, vm.ErrorMessage);
                StringAssert.Contains(vm.StatusMessage, "nice 调整为 7");
                Assert.IsTrue(session.IsConnected);
            }
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}
