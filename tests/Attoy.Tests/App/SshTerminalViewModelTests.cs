using System.Text;
using Attoy.App.ViewModels;
using Attoy.Core.Hosts;
using Attoy.Protocols.Ssh;

namespace Attoy.Tests.App;

/// <summary>Runs only with the e2esshd fixture env vars (ATTOY_SSH_IT_*), like the SSH integration tests.</summary>
[TestClass]
public sealed class SshTerminalViewModelTests
{
    [TestMethod]
    public async Task Ssh_terminal_connects_runs_command_resizes_and_closes()
    {
        if (!int.TryParse(Environment.GetEnvironmentVariable("ATTOY_SSH_IT_PORT"), out var port) || port == 0)
            Assert.Inconclusive("set ATTOY_SSH_IT_PORT to run e2esshd integration tests");
        var dir = Path.Combine(Path.GetTempPath(), "attoy-ssh-vm-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var host = new Host { Label = "e2esshd", Address = "127.0.0.1", Port = port, User = "spike" };
            var options = new SshConnectOptions
            {
                Host = "127.0.0.1",
                Port = port,
                User = "spike",
                Password = "secret",
                KnownHostsPath = Path.Combine(dir, "known_hosts"),
                HostKeyVerifier = (_, _) => ValueTask.FromResult(SshHostKeyDecision.TrustAndSave),
            };
            var vm = new SshTerminalViewModel(host, options);
            var markerSeen = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            vm.RedrawRequested += () =>
            {
                var screen = vm.Engine.GetScreenText();
                if (screen.Contains("ATTOY_SSH_42", StringComparison.Ordinal))
                    markerSeen.TrySetResult(screen);
            };
            await vm.StartAsync();
            await vm.SendInputAsync(Encoding.UTF8.GetBytes("echo ATTOY_SSH_$((40+2))\n"));
            var completed = await Task.WhenAny(markerSeen.Task, Task.Delay(TimeSpan.FromSeconds(8)));
            if (completed != markerSeen.Task)
                Assert.Fail("SSH shell did not echo marker; status=" + vm.StatusText + "; screen=" + vm.Engine.GetScreenText());
            StringAssert.Contains(await markerSeen.Task, "ATTOY_SSH_42");
            StringAssert.Contains(vm.StatusText, "已连接");
            vm.Resize(100, 30);
            Assert.AreEqual(100, vm.Engine.Columns);
            Assert.AreEqual(30, vm.Engine.Rows);
            vm.Close();
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}
