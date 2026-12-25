using Attoy.App.ViewModels;
using Attoy.Remote;

namespace Attoy.Tests.Remote;

[TestClass]
public sealed class RemoteProcessParserTests
{
    private const string Sample =
        "  PID TTY          TIME CMD\n" +
        "1234 1 root Ss 1.5 0.5 2048 4096 01:23 /usr/sbin/sshd -D\n" +
        " 2345  1234 deploy R+ 25.0 2.0 10240 65536 1-02:03:04 /usr/bin/python3 /srv/app.py --port 8080 --flag \"x y\"\n" +
        "4321 1234 root S 0.0 0.0 100 200 00:01 LC_ALL=C ps -e -o pid= -o ppid= -o user= -o stat= -o pcpu= -o pmem= -o rss= -o vsz= -o etime= -o args= 2>&1 | head -n 501\n" +
        "5432 1 root R 0.0 0.0 100 200 00:01 head -n 501\n" +
        "garbage line\n";

    [TestMethod]
    public void Parser_reads_ps_rows_skips_own_pipeline_and_keeps_full_command()
    {
        var list = RemoteProcessParser.Parse(Sample);
        Assert.HasCount(2, list);
        var sshd = list[0];
        Assert.AreEqual(1234, sshd.Pid);
        Assert.AreEqual(1, sshd.ParentPid);
        Assert.AreEqual("root", sshd.User);
        Assert.AreEqual("Ss", sshd.State);
        Assert.AreEqual(1.5, sshd.CpuPercent, 0.001);
        Assert.AreEqual(0.5, sshd.MemoryPercent, 0.001);
        Assert.AreEqual(2048UL * 1024, sshd.ResidentBytes);
        Assert.AreEqual(4096UL * 1024, sshd.VirtualBytes);
        Assert.AreEqual("01:23", sshd.Elapsed);
        Assert.AreEqual("/usr/sbin/sshd -D", sshd.Command);
        var app = list[1];
        Assert.AreEqual(2345, app.Pid);
        Assert.AreEqual(1234, app.ParentPid);
        Assert.AreEqual("deploy", app.User);
        Assert.AreEqual("R+", app.State);
        Assert.AreEqual(25.0, app.CpuPercent, 0.001);
        Assert.AreEqual("1-02:03:04", app.Elapsed);
        Assert.AreEqual("/usr/bin/python3 /srv/app.py --port 8080 --flag \"x y\"", app.Command);
    }

    [TestMethod]
    public void Parser_reports_malformed_when_no_valid_rows_and_bounds_command_and_count()
    {
        var bad = Assert.ThrowsExactly<RemoteProcessException>(() => RemoteProcessParser.Parse("ps: invalid option -- 'e'\n"));
        Assert.AreEqual(RemoteProcessErrorKind.Malformed, bad.Kind);
        StringAssert.Contains(bad.Message, "invalid option");
        Assert.IsEmpty(RemoteProcessParser.Parse(""));
        Assert.ThrowsExactly<RemoteProcessException>(() => RemoteProcessParser.Parse("0 1 root S 0 0 1 1 00:01 x"));
        Assert.ThrowsExactly<RemoteProcessException>(() => RemoteProcessParser.Parse("12 -1 root S 0 0 1 1 00:01 x"));
        Assert.ThrowsExactly<RemoteProcessException>(() => RemoteProcessParser.Parse("12 1 root S abc 0 1 1 00:01 x"));

        var longCommand = new string('x', 700);
        var single = RemoteProcessParser.Parse($"42 1 root S 0.0 0.0 1 1 00:01 {longCommand}");
        Assert.HasCount(1, single);
        Assert.AreEqual(501, single[0].Command.Length);
        StringAssert.EndsWith(single[0].Command, "…");

        var many = string.Join('\n', Enumerable.Range(1, 520).Select(i => $"{i + 100} 1 root S 0.0 0.0 1 1 00:01 cmd{i}"));
        Assert.HasCount(RemoteProcessCommands.MaxProcesses, RemoteProcessParser.Parse(many));
    }
}

[TestClass]
public sealed class RemoteProcessCommandsTests
{
    [TestMethod]
    public void Fixed_commands_only_interpolate_validated_numbers()
    {
        StringAssert.Contains(RemoteProcessCommands.ListCommand, "# attoy-process-list");
        StringAssert.Contains(RemoteProcessCommands.ListCommand, "ps -e -o pid= -o ppid=");
        Assert.AreEqual("kill -TERM 4242 2>&1 # attoy-process-action",
            RemoteProcessCommands.SignalCommand(4242, RemoteProcessSignal.Terminate));
        Assert.AreEqual("kill -KILL 4242 2>&1 # attoy-process-action",
            RemoteProcessCommands.SignalCommand(4242, RemoteProcessSignal.Kill));
        Assert.AreEqual("kill -HUP 4242 2>&1 # attoy-process-action",
            RemoteProcessCommands.SignalCommand(4242, RemoteProcessSignal.Hangup));
        Assert.AreEqual("renice 5 -p 4242 2>&1 # attoy-process-action",
            RemoteProcessCommands.ReniceCommand(4242, 5));
        Assert.AreEqual("renice -5 -p 4242 2>&1 # attoy-process-action",
            RemoteProcessCommands.ReniceCommand(4242, -5));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => RemoteProcessCommands.SignalCommand(0, RemoteProcessSignal.Kill));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => RemoteProcessCommands.SignalCommand(1, RemoteProcessSignal.Kill));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => RemoteProcessCommands.SignalCommand(-3, RemoteProcessSignal.Kill));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => RemoteProcessCommands.SignalCommand(42, (RemoteProcessSignal)99));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => RemoteProcessCommands.ReniceCommand(1, 5));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => RemoteProcessCommands.ReniceCommand(42, 20));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => RemoteProcessCommands.ReniceCommand(42, -21));
    }

    private sealed class DelegateExecutor : IRemoteCommandExecutor
    {
        private readonly Func<string, int, RemoteCommandResult> _handler;
        public DelegateExecutor(Func<string, int, RemoteCommandResult> handler) => _handler = handler;
        public List<string> Calls { get; } = [];
        public Task<RemoteCommandResult> RunAsync(string command, int maxOutputBytes, CancellationToken cancellationToken = default)
        {
            Calls.Add(command);
            return Task.FromResult(_handler(command, maxOutputBytes));
        }
    }

    [TestMethod]
    public async Task Client_lists_and_validates_command_results_errors_and_truncation()
    {
        var listOutput = "1234 1 root S 1.5 0.5 2048 4096 01:23 /usr/sbin/sshd -D\n";
        var executor = new DelegateExecutor((command, _) =>
        {
            if (command.Contains("# attoy-process-list")) return new RemoteCommandResult(0, listOutput, "", false);
            if (command.StartsWith("kill -TERM 9999")) return new RemoteCommandResult(1, "kill: (9999) - No such process\n", "", false);
            if (command.StartsWith("kill -KILL")) return new RemoteCommandResult(0, "", "", true);
            return new RemoteCommandResult(0, "renice: ok\n", "", false);
        });
        var client = new RemoteProcessClient(executor);
        var list = await client.ListProcessesAsync();
        Assert.HasCount(1, list);
        Assert.AreEqual("/usr/sbin/sshd -D", list[0].Command);
        Assert.AreEqual("renice: ok", await client.ReniceAsync(42, 5));
        CollectionAssert.Contains(executor.Calls, RemoteProcessCommands.ListCommand);
        var failed = await Assert.ThrowsExactlyAsync<RemoteProcessException>(() => client.SignalAsync(9999, RemoteProcessSignal.Terminate));
        Assert.AreEqual(RemoteProcessErrorKind.Failed, failed.Kind);
        StringAssert.Contains(failed.Message, "No such process");
        var truncated = await Assert.ThrowsExactlyAsync<RemoteProcessException>(() => client.SignalAsync(42, RemoteProcessSignal.Kill));
        Assert.AreEqual(RemoteProcessErrorKind.TooLarge, truncated.Kind);

        var listFailedExecutor = new DelegateExecutor((_, _) => new RemoteCommandResult(1, "ps: not found\n", "", false));
        var listFailed = await Assert.ThrowsExactlyAsync<RemoteProcessException>(() => new RemoteProcessClient(listFailedExecutor).ListProcessesAsync());
        Assert.AreEqual(RemoteProcessErrorKind.Failed, listFailed.Kind);
        StringAssert.Contains(listFailed.Message, "not found");

        var truncExecutor = new DelegateExecutor((_, _) => new RemoteCommandResult(0, "partial", "", true));
        var trunc = await Assert.ThrowsExactlyAsync<RemoteProcessException>(() => new RemoteProcessClient(truncExecutor).ListProcessesAsync());
        Assert.AreEqual(RemoteProcessErrorKind.TooLarge, trunc.Kind);
    }
}

[TestClass]
public sealed class RemoteProcessesViewModelTests
{
    private const string ListOutput =
        "1234 1 root S 1.5 0.5 2048 4096 01:23 /usr/sbin/sshd -D\n" +
        "2345 1234 deploy R 25.0 2.0 10240 65536 00:42 /usr/bin/python3 /srv/app.py --port 8080\n";

    private sealed class FakeExecutor : IRemoteCommandExecutor
    {
        public List<string> Calls { get; } = [];
        public Func<string, RemoteCommandResult>? Handler { get; set; }
        public Func<string, CancellationToken, Task<RemoteCommandResult>>? AsyncHandler { get; set; }

        public Task<RemoteCommandResult> RunAsync(string command, int maxOutputBytes, CancellationToken cancellationToken = default)
        {
            Calls.Add(command);
            if (AsyncHandler is not null) return AsyncHandler(command, cancellationToken);
            return Task.FromResult(Handler?.Invoke(command) ?? new RemoteCommandResult(0, "", "", false));
        }
    }

    private static FakeExecutor CreateExecutor()
    {
        return new FakeExecutor
        {
            Handler = command => command.Contains("# attoy-process-list")
                ? new RemoteCommandResult(0, ListOutput, "", false)
                : new RemoteCommandResult(0, "", "", false),
        };
    }

    [TestMethod]
    public async Task ViewModel_loads_searches_sorts_confirms_and_executes_actions()
    {
        var executor = CreateExecutor();
        using var vm = new RemoteProcessesViewModel(executor, "e2e · spike@127.0.0.1", action => action());
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.IsFalse(vm.HasError, vm.ErrorMessage);
        Assert.HasCount(2, vm.Processes);
        Assert.AreEqual("2 / 2 个进程", vm.CountText);
        Assert.AreEqual(2345, vm.SelectedProcess!.Process.Pid); // CPU descending
        StringAssert.Contains(vm.SelectedProcess.SummaryLine, "deploy");
        StringAssert.Contains(vm.SelectedProcess.SummaryLine, "RSS 10 MiB");

        vm.SearchQuery = "root";
        Assert.HasCount(1, vm.Processes);
        Assert.AreEqual(1234, vm.Processes[0].Process.Pid);
        vm.SearchQuery = "9999";
        Assert.IsEmpty(vm.Processes);
        Assert.IsFalse(vm.HasProcesses);
        Assert.IsNull(vm.SelectedProcess);
        vm.SearchQuery = "";
        vm.SelectedSort = vm.SortOptions.First(o => o.Value == "pid");
        Assert.AreEqual(1234, vm.Processes[0].Process.Pid);

        vm.SelectedProcess = vm.Processes[0]; // 1234
        vm.RequestTerminateCommand.Execute(null);
        Assert.IsTrue(vm.IsConfirming);
        StringAssert.Contains(vm.ConfirmMessage, "1234");
        StringAssert.Contains(vm.ConfirmMessage, "SIGTERM");
        Assert.IsFalse(executor.Calls.Any(c => c.StartsWith("kill -TERM")));
        Assert.IsFalse(vm.CanAct);
        await vm.ConfirmActionCommand.ExecuteAsync(null);
        Assert.IsFalse(vm.IsConfirming);
        Assert.IsFalse(vm.HasError, vm.ErrorMessage);
        CollectionAssert.Contains(executor.Calls, "kill -TERM 1234 2>&1 # attoy-process-action");
        StringAssert.Contains(vm.StatusMessage, "已执行");
        Assert.HasCount(2, vm.Processes);

        vm.SelectedProcess = vm.Processes.First(p => p.Process.Pid == 2345);
        vm.RequestKillCommand.Execute(null);
        StringAssert.Contains(vm.ConfirmMessage, "SIGKILL");
        await vm.ConfirmActionCommand.ExecuteAsync(null);
        CollectionAssert.Contains(executor.Calls, "kill -KILL 2345 2>&1 # attoy-process-action");

        vm.SelectedProcess = vm.Processes.First(p => p.Process.Pid == 1234);
        vm.NiceInput = "5";
        vm.RequestReniceCommand.Execute(null);
        Assert.IsTrue(vm.IsConfirming);
        StringAssert.Contains(vm.ConfirmMessage, "nice 调整为 5");
        await vm.ConfirmActionCommand.ExecuteAsync(null);
        CollectionAssert.Contains(executor.Calls, "renice 5 -p 1234 2>&1 # attoy-process-action");

        vm.NiceInput = "20";
        var callsBefore = executor.Calls.Count;
        vm.RequestReniceCommand.Execute(null);
        Assert.IsFalse(vm.IsConfirming);
        Assert.IsTrue(vm.HasError);
        StringAssert.Contains(vm.ErrorMessage, "nice");
        Assert.HasCount(callsBefore, executor.Calls);

        vm.NiceInput = "10";
        vm.RequestKillCommand.Execute(null);
        Assert.IsTrue(vm.IsConfirming);
        vm.CancelConfirmCommand.Execute(null);
        Assert.IsFalse(vm.IsConfirming);
        StringAssert.Contains(vm.StatusMessage, "已取消");
    }

    [TestMethod]
    public async Task ViewModel_reports_list_and_action_errors_and_disposes_queries()
    {
        var listFail = new FakeExecutor
        {
            Handler = _ => new RemoteCommandResult(1, "ps: not found\n", "", false),
        };
        using (var vm = new RemoteProcessesViewModel(listFail, "host", action => action()))
        {
            await vm.RefreshCommand.ExecuteAsync(null);
            Assert.IsEmpty(vm.Processes);
            Assert.IsTrue(vm.HasError);
            StringAssert.Contains(vm.ErrorMessage, "not found");
            Assert.AreEqual("读取进程列表失败", vm.StatusMessage);
            Assert.IsFalse(vm.IsLoading);
        }

        var actionFail = CreateExecutor();
        actionFail.Handler = command => command.StartsWith("kill -TERM")
            ? new RemoteCommandResult(1, "kill: Operation not permitted\n", "", false)
            : new RemoteCommandResult(0, ListOutput, "", false);
        using (var vm = new RemoteProcessesViewModel(actionFail, "host", action => action()))
        {
            await vm.RefreshCommand.ExecuteAsync(null);
            vm.SelectedProcess = vm.Processes.First(p => p.Process.Pid == 1234);
            vm.RequestTerminateCommand.Execute(null);
            await vm.ConfirmActionCommand.ExecuteAsync(null);
            Assert.IsTrue(vm.HasError);
            StringAssert.Contains(vm.ErrorMessage, "Operation not permitted");
            Assert.AreEqual("进程操作失败", vm.StatusMessage);
            Assert.IsFalse(vm.IsLoading);
            Assert.AreEqual(1, actionFail.Calls.Count(c => c.Contains("# attoy-process-list")));
        }

        var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var hanging = new FakeExecutor
        {
            AsyncHandler = async (_, token) =>
            {
                blocked.TrySetResult();
                try { await Task.Delay(Timeout.Infinite, token); }
                catch (OperationCanceledException) { cancelled.TrySetResult(); throw; }
                return new RemoteCommandResult(0, "", "", false);
            },
        };
        var hangingVm = new RemoteProcessesViewModel(hanging, "host", action => action());
        var refresh = hangingVm.RefreshCommand.ExecuteAsync(null);
        await blocked.Task.WaitAsync(TimeSpan.FromSeconds(2));
        hangingVm.Dispose();
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await refresh.WaitAsync(TimeSpan.FromSeconds(2));
    }
}
