using System.Text;
using Attoy.Protocols.Local;

namespace Attoy.Tests.Local;

[TestClass]
public sealed class LocalPtyTests
{
    [TestMethod]
    public async Task Spawns_shell_reads_output_writes_input_resizes_and_exits()
    {
        var shell = OperatingSystem.IsWindows()
            ? (Environment.GetEnvironmentVariable("COMSPEC") ?? "cmd.exe")
            : "/bin/sh";
        var options = new LocalShellOptions
        {
            Shell = shell,
            Args = OperatingSystem.IsWindows() ? ["/Q"] : [],
            Columns = 80,
            Rows = 24,
            Environment = new Dictionary<string, string> { ["ATTOY_PTY_TEST"] = "1" },
        };
        await using var session = await LocalPtySession.StartAsync(options);
        Assert.IsGreaterThan(0, session.ProcessId);
        var marker = "ATTOY_LOCAL_42";
        var command = OperatingSystem.IsWindows()
            ? "echo ATTOY_LOCAL_%NUMBER%42\r\n"
            : "echo ATTOY_LOCAL_$((40+2))\n";
        if (OperatingSystem.IsWindows())
        {
            command = "set /a N=40+2\r\necho ATTOY_LOCAL_%N%\r\n";
        }
        await session.WriteAsync(Encoding.UTF8.GetBytes(command));
        var output = await ReadUntilAsync(session, marker, TimeSpan.FromSeconds(8));
        StringAssert.Contains(output, marker);
        Assert.IsFalse(session.Exited);
        session.Resize(100, 30);

        await session.WriteAsync(Encoding.UTF8.GetBytes(OperatingSystem.IsWindows() ? "exit\r\n" : "exit\n"));
        using var exitCts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var exitTask = session.WaitForExitAsync(exitCts.Token);
        var drain = new byte[2048];
        var tail = new StringBuilder();
        while (!exitTask.IsCompleted)
        {
            try
            {
                var n = await session.ReadAsync(drain, exitCts.Token);
                if (n <= 0) break;
                tail.Append(Encoding.UTF8.GetString(drain, 0, n));
            }
            catch (OperationCanceledException) { break; }
        }
        if (!exitTask.IsCompleted)
        {
            try { await exitTask; } catch (OperationCanceledException) { }
        }
        Assert.IsTrue(exitTask.IsCompletedSuccessfully, "shell did not exit; tail=" + tail);
        Assert.AreEqual(0, exitTask.Result);
        Assert.IsTrue(session.Exited);
    }

    [TestMethod]
    public void Detector_finds_at_least_one_shell()
    {
        var shells = LocalShellDetector.Detect();
        Assert.IsNotEmpty(shells);
        Assert.IsTrue(shells.All(s => File.Exists(s.Path)));
    }

    private static async Task<string> ReadUntilAsync(LocalPtySession session, string marker, TimeSpan timeout)
    {
        var sb = new StringBuilder();
        var buffer = new byte[2048];
        using var cts = new CancellationTokenSource(timeout);
        try
        {
            while (!sb.ToString().Contains(marker, StringComparison.Ordinal))
            {
                var n = await session.ReadAsync(buffer, cts.Token);
                if (n <= 0) break;
                sb.Append(Encoding.UTF8.GetString(buffer, 0, n));
            }
        }
        catch (OperationCanceledException) { }
        return sb.ToString();
    }
}
