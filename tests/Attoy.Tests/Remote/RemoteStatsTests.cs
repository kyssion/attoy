using Attoy.App.ViewModels;
using Attoy.Remote;

namespace Attoy.Tests.Remote;

[TestClass]
public sealed class RemoteStatsDecoderTests
{
    private static List<string> FixtureCycle(int second, int valueOffset = 0)
    {
        return
        [
            $"gop-core 0 {10 + 50 * second + valueOffset} {100 + 100 * second}",
            $"gop-core 1 {20 + 80 * second + valueOffset} {100 + 100 * second}",
            "gop-net-primary eth0",
            "attoy-swap 1024 256",
            "attoy-load 0.50 0.25 0.10",
            "attoy-disk / 1000 400",
            "attoy-disk /home 2000 1500",
            "gop-gpu-nvidia 0, NVIDIA A100, 37, 1024, 40960, 45, 120.5",
            $"gop-stats-v2 {375 * second} {1000 * second} {131072 * second} {65536 * second} 8388608 5242880 {second}.00",
        ];
    }

    [TestMethod]
    public void Decoder_computes_interval_sample_with_cores_swap_load_disks_and_gpu()
    {
        var decoder = new RemoteStatsDecoder();
        RemoteStatsSample? sample = null;
        foreach (var line in FixtureCycle(1))
        {
            Assert.IsTrue(decoder.TryAccept(line, out var parsed, out var error), error);
            Assert.IsNull(parsed);
        }
        foreach (var line in FixtureCycle(2))
        {
            Assert.IsTrue(decoder.TryAccept(line, out var parsed, out var error), error);
            if (parsed is not null) sample = parsed;
        }
        Assert.IsNotNull(sample);
        Assert.AreEqual(37.5, sample.CpuPercent, 0.001);
        Assert.HasCount(2, sample.Cores);
        Assert.AreEqual("0", sample.Cores[0].Id);
        Assert.AreEqual(50.0, sample.Cores[0].Percent, 0.001);
        Assert.AreEqual("1", sample.Cores[1].Id);
        Assert.AreEqual(80.0, sample.Cores[1].Percent, 0.001);
        Assert.AreEqual(8UL * 1024 * 1024 * 1024, sample.MemoryTotalBytes);
        Assert.AreEqual(3UL * 1024 * 1024 * 1024, sample.MemoryUsedBytes);
        Assert.AreEqual(37.5, sample.MemoryPercent, 0.001);
        Assert.AreEqual(131072.0, sample.ReceiveBytesPerSecond, 0.001);
        Assert.AreEqual(65536.0, sample.SendBytesPerSecond, 0.001);
        Assert.AreEqual("eth0", sample.NetworkInterface);
        Assert.AreEqual(2.0, sample.UptimeSeconds, 0.001);
        Assert.AreEqual(768UL * 1024, sample.SwapUsedBytes);
        Assert.AreEqual(1024UL * 1024, sample.SwapTotalBytes);
        Assert.IsNotNull(sample.LoadAverage);
        Assert.AreEqual(0.5, sample.LoadAverage!.OneMinute, 0.001);
        Assert.AreEqual(0.25, sample.LoadAverage.FiveMinutes, 0.001);
        Assert.AreEqual(0.1, sample.LoadAverage.FifteenMinutes, 0.001);
        Assert.HasCount(2, sample.Disks);
        Assert.AreEqual("/", sample.Disks[0].MountPoint);
        Assert.AreEqual(600UL * 1024, sample.Disks[0].UsedBytes);
        Assert.AreEqual(60.0, sample.Disks[0].UsedPercent, 0.001);
        Assert.HasCount(1, sample.Gpus);
        Assert.AreEqual("NVIDIA A100", sample.Gpus[0].Name);
        Assert.AreEqual(37.0, sample.Gpus[0].UtilizationPercent!.Value, 0.001);
        Assert.AreEqual(1024UL * 1024 * 1024, sample.Gpus[0].MemoryUsedBytes);
        Assert.AreEqual(45.0, sample.Gpus[0].TemperatureCelsius!.Value, 0.001);
        Assert.AreEqual(120.5, sample.Gpus[0].PowerWatts!.Value, 0.001);
    }

    [TestMethod]
    public void Decoder_zeros_network_rate_when_primary_interface_changes()
    {
        var decoder = new RemoteStatsDecoder();
        Feed(decoder, FixtureCycle(1));
        var changed = FixtureCycle(2).Select(line =>
            line.StartsWith("gop-net-primary", StringComparison.Ordinal) ? "gop-net-primary eth1" : line).ToList();
        RemoteStatsSample? sample = null;
        foreach (var line in changed)
        {
            Assert.IsTrue(decoder.TryAccept(line, out var parsed, out var error), error);
            if (parsed is not null) sample = parsed;
        }
        Assert.IsNotNull(sample);
        Assert.AreEqual("eth1", sample.NetworkInterface);
        Assert.AreEqual(0, sample.ReceiveBytesPerSecond);
        Assert.AreEqual(0, sample.SendBytesPerSecond);
    }

    [TestMethod]
    public void Decoder_rejects_malformed_lines_and_reports_unsupported_platform()
    {
        var decoder = new RemoteStatsDecoder();
        Assert.IsFalse(decoder.TryAccept("gop-stats-unsupported Linux", out _, out var unsupported));
        StringAssert.Contains(unsupported, "Linux");

        Assert.IsFalse(decoder.TryAccept("gop-stats-v2 1 2 3 4 0 0 1.0", out _, out var zeroMemory));
        Assert.IsNotNull(zeroMemory);
        Assert.IsFalse(decoder.TryAccept("gop-stats-v2 1 2 3 4 100 200 1.0", out _, out var availTooLarge));
        Assert.IsNotNull(availTooLarge);
        Assert.IsFalse(decoder.TryAccept("gop-stats-v2 1 2 3 4 100 50 -1.0", out _, out var negativeUptime));
        Assert.IsNotNull(negativeUptime);
        Assert.IsFalse(decoder.TryAccept("gop-core 0 20 10", out _, out var busyTooLarge));
        Assert.IsNotNull(busyTooLarge);
        Assert.IsFalse(decoder.TryAccept("gop-net-primary bad iface", out _, out var badInterface));
        Assert.IsNotNull(badInterface);
        Assert.IsFalse(decoder.TryAccept("gop-stats-v2 1 2 3 4 100 50 NaN", out _, out var nanUptime));
        Assert.IsNotNull(nanUptime);
        Assert.IsFalse(decoder.TryAccept("unknown-line", out _, out var unknown));
        Assert.IsNotNull(unknown);
        Assert.IsFalse(decoder.TryAccept(new string('x', 17000), out _, out var tooLong));
        Assert.IsNotNull(tooLong);
    }

    [TestMethod]
    public void Decoder_ignores_out_of_order_counter_reset_until_next_valid_interval()
    {
        var decoder = new RemoteStatsDecoder();
        Feed(decoder, FixtureCycle(3));
        // Clock moved backwards: no sample, but the new reading becomes the baseline.
        var reset = decoder.TryAccept("gop-stats-v2 100 200 1000 500 8388608 5242880 1.00", out var resetSample, out var resetError);
        Assert.IsTrue(reset, resetError);
        Assert.IsNull(resetSample);
        var next = decoder.TryAccept("gop-stats-v2 200 400 2000 1000 8388608 5242880 2.00", out var sample, out var error);
        Assert.IsTrue(next, error);
        Assert.IsNotNull(sample);
        Assert.AreEqual(50.0, sample.CpuPercent, 0.001);
    }

    [TestMethod]
    public void Command_builder_uses_fixed_marker_script_and_validated_interval()
    {
        Assert.IsTrue(RemoteStatsCommand.IsValidInterval(1));
        Assert.IsTrue(RemoteStatsCommand.IsValidInterval(60));
        Assert.IsFalse(RemoteStatsCommand.IsValidInterval(3));
        var command = RemoteStatsCommand.Build(5);
        StringAssert.StartsWith(command, "exec /bin/sh -c '");
        StringAssert.EndsWith(command, "'");
        StringAssert.Contains(command, "# motty-stats-v2");
        StringAssert.Contains(command, "sleep 5");
        StringAssert.Contains(command, "gop-stats-v2");
        StringAssert.Contains(command, "attoy-disk");
        Assert.DoesNotContain("@INTERVAL@", command);
        var fallback = RemoteStatsCommand.Build(3);
        StringAssert.Contains(fallback, "sleep 2");
        Assert.AreEqual(fallback, RemoteStatsCommand.Build(2));
    }

    [TestMethod]
    public void Formatting_handles_bytes_rates_and_uptime()
    {
        Assert.AreEqual("3 GiB", RemoteStatsFormat.Bytes(3UL * 1024 * 1024 * 1024));
        Assert.AreEqual("1.5 MiB", RemoteStatsFormat.Bytes(1536 * 1024));
        Assert.AreEqual("128 KiB/s", RemoteStatsFormat.Rate(131072));
        Assert.AreEqual("2天 3小时 4分", RemoteStatsFormat.Uptime((2 * 86400) + (3 * 3600) + (4 * 60)));
        Assert.AreEqual("5分 6秒", RemoteStatsFormat.Uptime(306));
    }

    private static void Feed(RemoteStatsDecoder decoder, IEnumerable<string> lines)
    {
        foreach (var line in lines)
            Assert.IsTrue(decoder.TryAccept(line, out _, out var error), error);
    }
}

[TestClass]
public sealed class RemoteStatsSessionTests
{
    private sealed class ScriptRunner : IRemoteCommandRunner
    {
        private readonly Func<CancellationToken, Func<string, bool>, Task> _script;
        public ScriptRunner(Func<CancellationToken, Func<string, bool>, Task> script) => _script = script;
        public string? LastCommand { get; private set; }
        public int LastMaxLineBytes { get; private set; }
        public Task StreamAsync(string command, int maxLineBytes, Func<string, bool> onLine, CancellationToken cancellationToken = default)
        {
            LastCommand = command;
            LastMaxLineBytes = maxLineBytes;
            return _script(cancellationToken, onLine);
        }
    }

    private static IEnumerable<string> Lines(int seconds)
    {
        for (var i = 1; i <= seconds; i++)
        {
            yield return $"gop-stats-v2 {375 * i} {1000 * i} {131072 * i} {65536 * i} 8388608 5242880 {i}.00";
        }
    }

    [TestMethod]
    public async Task Session_streams_samples_until_stream_ends()
    {
        ScriptRunner? runner = null;
        var script = new ScriptRunner((_, onLine) =>
        {
            foreach (var line in Lines(3)) onLine(line);
            return Task.CompletedTask;
        });
        runner = script;
        var session = new RemoteStatsSession(runner, 5);
        var samples = new List<RemoteStatsSample>();
        session.SampleReceived += samples.Add;
        await session.RunAsync();
        Assert.HasCount(2, samples);
        Assert.AreEqual(37.5, samples[1].CpuPercent, 0.001);
        StringAssert.Contains(script.LastCommand, "# motty-stats-v2");
        StringAssert.Contains(script.LastCommand, "sleep 5");
        Assert.AreEqual(RemoteStatsCommand.DefaultMaxLineBytes, script.LastMaxLineBytes);
    }

    [TestMethod]
    public async Task Session_reports_unsupported_and_early_end_errors()
    {
        var unsupported = new ScriptRunner((_, onLine) =>
        {
            onLine("gop-stats-unsupported Plan9");
            return Task.CompletedTask;
        });
        var ex = await Assert.ThrowsExactlyAsync<RemoteStatsException>(() => new RemoteStatsSession(unsupported).RunAsync());
        StringAssert.Contains(ex.Message, "Plan9");

        var empty = new ScriptRunner((_, _) => Task.CompletedTask);
        var end = await Assert.ThrowsExactlyAsync<RemoteStatsException>(() => new RemoteStatsSession(empty).RunAsync());
        StringAssert.Contains(end.Message, "结束");
    }

    [TestMethod]
    public async Task Session_times_out_when_stream_stalls_before_first_reading()
    {
        var stalled = new ScriptRunner((token, _) => Task.Delay(Timeout.Infinite, token));
        var session = new RemoteStatsSession(stalled, 2, firstReadingTimeout: TimeSpan.FromMilliseconds(40), stallTimeout: TimeSpan.FromMilliseconds(60));
        var ex = await Assert.ThrowsExactlyAsync<RemoteStatsTimeoutException>(() => session.RunAsync());
        StringAssert.Contains(ex.Message, "超时");
    }
}

[TestClass]
public sealed class RemoteStatsViewModelTests
{
    private sealed class ScriptRunner : IRemoteCommandRunner
    {
        private readonly Func<CancellationToken, Func<string, bool>, Task> _script;
        public ScriptRunner(Func<CancellationToken, Func<string, bool>, Task> script) => _script = script;
        public Task StreamAsync(string command, int maxLineBytes, Func<string, bool> onLine, CancellationToken cancellationToken = default) =>
            _script(cancellationToken, onLine);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 6000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) Assert.Fail("timed out waiting for condition");
            await Task.Delay(15);
        }
    }

    private static IRemoteCommandRunner MonitoringRunner(Func<CancellationToken, Func<string, bool>, Task>? script = null)
    {
        return new ScriptRunner(script ?? (async (token, onLine) =>
        {
            onLine("gop-core 0 0 100");
            onLine("gop-net-primary eth0");
            onLine("attoy-swap 1024 512");
            onLine("attoy-load 0.10 0.20 0.30");
            onLine("attoy-disk / 1000 250");
            onLine("gop-stats-v2 375 1000 131072 65536 8388608 5242880 1.00");
            onLine("gop-core 0 50 200");
            onLine("gop-net-primary eth0");
            onLine("attoy-swap 1024 512");
            onLine("attoy-load 0.10 0.20 0.30");
            onLine("attoy-disk / 1000 250");
            onLine("gop-stats-v2 750 2000 262144 131072 8388608 5242880 2.00");
            await Task.Delay(Timeout.Infinite, token);
        }));
    }

    [TestMethod]
    public async Task ViewModel_starts_stops_formats_metrics_and_history()
    {
        var vm = new RemoteStatsViewModel(action => action());
        var runnerCalls = 0;
        vm.Configure(() => { runnerCalls++; return MonitoringRunner(); }, "e2e · spike@127.0.0.1", "session-1");
        vm.IntervalSeconds = 5;
        vm.StartMonitoringCommand.Execute(null);
        await WaitUntilAsync(() => vm.History.Count == 1 && !vm.HasError);
        Assert.IsTrue(vm.IsRunning);
        Assert.AreEqual(1, runnerCalls);
        Assert.AreEqual("37.5%", vm.CpuText);
        StringAssert.Contains(vm.MemoryText, "3 GiB / 8 GiB");
        StringAssert.Contains(vm.MemoryText, "37.5%");
        StringAssert.Contains(vm.NetworkText, "128 KiB/s");
        StringAssert.Contains(vm.NetworkText, "64 KiB/s");
        Assert.AreEqual("512 KiB / 1 MiB", vm.SwapText);
        StringAssert.Contains(vm.LoadText, "0.10 / 0.20 / 0.30");
        StringAssert.Contains(vm.DisksText, "/ 75%");
        StringAssert.Contains(vm.UptimeText, "2秒");
        Assert.AreEqual("0:50%", vm.CoresText);
        Assert.IsTrue(vm.HasHistory);
        var summary = vm.History[0].Summary;
        StringAssert.Contains(summary, "CPU 37.5%");
        StringAssert.Contains(summary, "内存 3 GiB / 8 GiB");

        var runTask = vm.RunTask;
        vm.StopMonitoringCommand.Execute(null);
        Assert.IsFalse(vm.IsRunning);
        Assert.AreEqual("已停止监控。", vm.StatusMessage);
        Assert.IsNotNull(runTask);
        await runTask!.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.HasCount(1, vm.History); // old session events after stop are ignored
    }

    [TestMethod]
    public async Task ViewModel_handles_missing_target_errors_and_target_switch()
    {
        var vm = new RemoteStatsViewModel(action => action());
        vm.Configure(null, "未选择", null);
        vm.StartMonitoringCommand.Execute(null);
        Assert.IsFalse(vm.IsRunning);
        StringAssert.Contains(vm.ErrorMessage, "没有可用");

        vm.Configure(() => MonitoringRunner(), "target A", "key-a");
        vm.StartMonitoringCommand.Execute(null);
        await WaitUntilAsync(() => vm.History.Count == 1);
        Assert.IsTrue(vm.IsRunning);
        vm.Configure(() => MonitoringRunner(), "target B", "key-b");
        Assert.IsFalse(vm.IsRunning);
        StringAssert.Contains(vm.StatusMessage, "切换");
        Assert.AreEqual("target B", vm.TargetLabel);

        vm.Configure(() => new ScriptRunner((_, onLine) =>
        {
            onLine("gop-stats-unsupported Plan9");
            return Task.CompletedTask;
        }), "bad target", "key-bad");
        vm.ErrorMessage = string.Empty;
        vm.StartMonitoringCommand.Execute(null);
        await WaitUntilAsync(() => vm.HasError);
        Assert.IsFalse(vm.IsRunning);
        StringAssert.Contains(vm.ErrorMessage, "Plan9");
        StringAssert.Contains(vm.StatusMessage, "失败");
    }

    [TestMethod]
    public async Task ViewModel_caps_history_to_latest_120_rows()
    {
        var vm = new RemoteStatsViewModel(action => action());
        vm.Configure(() => new ScriptRunner((_, onLine) =>
        {
            for (var i = 1; i <= 130; i++)
            {
                onLine($"gop-stats-v2 {375 * i} {1000 * i} {131072 * i} {65536 * i} 8388608 5242880 {i}.00");
            }
            return Task.CompletedTask;
        }), "long", "long");
        vm.StartMonitoringCommand.Execute(null);
        await WaitUntilAsync(() => !vm.IsRunning && vm.History.Count == RemoteStatsViewModel.MaxHistory);
        Assert.HasCount(120, vm.History);
        Assert.AreEqual(11.0, vm.History[0].Sample.UptimeSeconds, 0.001);
        Assert.AreEqual(130.0, vm.History[^1].Sample.UptimeSeconds, 0.001);
        Assert.AreEqual("监控命令已结束。", vm.StatusMessage);
    }
}
