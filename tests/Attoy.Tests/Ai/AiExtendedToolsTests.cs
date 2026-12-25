using System.Security.Cryptography;
using System.Text;
using Attoy.Ai;
using Attoy.App.Services;
using Attoy.Core.Hosts;
using Attoy.Core.Records;
using Attoy.Core.Settings;
using Attoy.Infrastructure.Storage;
using Attoy.Remote;
using Attoy.Security;

namespace Attoy.Tests.Ai;

[TestClass]
public sealed class AiBackgroundTaskTests
{
    private sealed class TempEnv : IDisposable
    {
        public string Dir { get; }
        public AppServices Services { get; }
        public TempEnv()
        {
            Dir = Path.Combine(Path.GetTempPath(), "attoy-ai-bg-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Dir);
            var store = ConfigStore.Open(Path.Combine(Dir, "config.db"));
            var vault = VaultStore.OpenOrCreate(Path.Combine(Dir, "vault.json"), new MemoryKeyStore());
            Services = new AppServices(store, new SettingsService(store), new HostCatalog(store), Dir, vault);
        }
        public void Dispose()
        {
            Services.Dispose();
            try { Directory.Delete(Dir, true); } catch (IOException) { }
        }
    }

    private sealed class StreamingRunner : IRemoteCommandRunner
    {
        public Func<CancellationToken, Func<string, bool>, Task> Script { get; set; } =
            (_, _) => Task.CompletedTask;
        public List<string> Commands { get; } = [];
        public int LastMaxLineBytes { get; private set; }

        public Task StreamAsync(string command, int maxLineBytes, Func<string, bool> onLine, CancellationToken cancellationToken = default)
        {
            Commands.Add(command);
            LastMaxLineBytes = maxLineBytes;
            return Script(cancellationToken, onLine);
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 3000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) Assert.Fail("timed out waiting for condition");
            await Task.Delay(10);
        }
    }

    [TestMethod]
    public async Task Manager_streams_output_paginates_completes_stops_and_handles_failure()
    {
        var runner = new StreamingRunner
        {
            Script = (_, onLine) =>
            {
                onLine("line1");
                onLine("line2");
                onLine("line3");
                return Task.CompletedTask;
            },
        };
        using (var manager = new AiBackgroundTaskManager())
        {
            var task = manager.Start(runner, "tail log");
            Assert.AreEqual("task_1", task.Id);
            await WaitUntilAsync(() => manager.Poll("task_1", 0, 1)!.State == "Completed");
            Assert.AreEqual(16384, runner.LastMaxLineBytes);
            CollectionAssert.AreEqual(new[] { "tail log" }, runner.Commands);
            var first = manager.Poll("task_1", 0, 5)!;
            Assert.AreEqual("line1", first.Output);
            Assert.AreEqual("task_1", first.Id);
            Assert.AreEqual(5, first.NextOffset);
            Assert.IsTrue(first.HasMore);
            Assert.AreEqual(18, first.OutputLength);
            var rest = manager.Poll("task_1", first.NextOffset, 100)!;
            Assert.AreEqual("\nline2\nline3\n", rest.Output);
            Assert.IsFalse(rest.HasMore);
            Assert.IsFalse(rest.IsRunning);
            Assert.IsNull(manager.Poll("missing", 0, 10));
            Assert.IsEmpty(manager.List().Where(item => item.Id == "missing"));
        }

        var blocking = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blockingRunner = new StreamingRunner
        {
            Script = async (token, onLine) =>
            {
                onLine("running");
                blocking.TrySetResult();
                try { await Task.Delay(Timeout.Infinite, token); }
                catch (OperationCanceledException) { cancelled.TrySetResult(); throw; }
            },
        };
        using (var manager = new AiBackgroundTaskManager())
        {
            var task = manager.Start(blockingRunner, "sleep 100");
            await blocking.Task.WaitAsync(TimeSpan.FromSeconds(2));
            await WaitUntilAsync(() => manager.Poll(task.Id, 0, 100)!.Output.Contains("running"));
            Assert.IsTrue(manager.Stop(task.Id));
            await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(2));
            await WaitUntilAsync(() => manager.Poll(task.Id, 0, 100)!.State == "Stopped");
            Assert.IsFalse(manager.Stop(task.Id));
            Assert.IsFalse(manager.Stop("missing"));
        }

        var failing = new StreamingRunner
        {
            Script = (_, _) => Task.FromException(new InvalidOperationException("stream boom")),
        };
        using (var manager = new AiBackgroundTaskManager())
        {
            var task = manager.Start(failing, "boom");
            await WaitUntilAsync(() => manager.Poll(task.Id, 0, 100)!.State == "Failed");
            var poll = manager.Poll(task.Id, 0, 100)!;
            Assert.AreEqual("Failed", poll.State);
            Assert.AreEqual("stream boom", poll.Error);
        }
    }

    [TestMethod]
    public async Task Manager_limits_parallel_tasks_and_dispose_cancels_running_work()
    {
        var tokens = new List<CancellationToken>();
        var runner = new StreamingRunner
        {
            Script = async (token, onLine) =>
            {
                lock (tokens) tokens.Add(token);
                onLine("started");
                await Task.Delay(Timeout.Infinite, token);
            },
        };
        var manager = new AiBackgroundTaskManager();
        for (var i = 0; i < AiBackgroundTaskManager.MaxRunningTasks; i++)
            manager.Start(runner, "sleep " + i);
        var ex = Assert.ThrowsExactly<InvalidOperationException>(() => manager.Start(runner, "one too many"));
        StringAssert.Contains(ex.Message, "上限");
        await WaitUntilAsync(() => tokens.Count == AiBackgroundTaskManager.MaxRunningTasks);
        manager.Dispose();
        await WaitUntilAsync(() => tokens.All(token => token.IsCancellationRequested));
        Assert.ThrowsExactly<ObjectDisposedException>(() => manager.Start(runner, "after dispose"));
    }

    [TestMethod]
    public async Task Terminal_start_poll_stop_tools_respect_risk_and_validation()
    {
        using var env = new TempEnv();
        var runner = new StreamingRunner
        {
            Script = (_, onLine) =>
            {
                onLine("hello");
                onLine("world");
                return Task.CompletedTask;
            },
        };
        using var host = new AiToolHost(env.Services, hostLabel: () => "prod-1", remoteStreamRunner: () => runner);
        var start = new TerminalStartTool();
        var poll = new TerminalPollTool();
        var stop = new TerminalStopTool();
        Assert.AreEqual(AiRiskLevel.High, start.BaseRisk);
        Assert.AreEqual(AiRiskLevel.High, start.AssessRisk("{\"command\":\"tail -f x\"}"));
        Assert.AreEqual(AiRiskLevel.Critical, start.AssessRisk("{\"command\":\"rm -rf /\"}"));
        StringAssert.Contains(start.DescribeImpact("{\"command\":\"tail -f x\"}"), "tail -f x");
        Assert.AreEqual(AiRiskLevel.Low, poll.BaseRisk);
        Assert.AreEqual(AiRiskLevel.Medium, stop.BaseRisk);

        var missing = await start.ExecuteAsync(host, "{}");
        Assert.IsFalse(missing.Success);
        StringAssert.Contains(missing.Output, "command");
        var noSession = await start.ExecuteAsync(new AiToolHost(env.Services), "{\"command\":\"ls\"}");
        Assert.IsFalse(noSession.Success);
        StringAssert.Contains(noSession.Output, "没有已连接");

        var started = await start.ExecuteAsync(host, "{\"command\":\"build\"}");
        Assert.IsTrue(started.Success);
        StringAssert.Contains(started.Output, "task_1");
        await WaitUntilAsync(() => host.BackgroundTasks.Poll("task_1", 0, 10)!.State == "Completed");
        var polled = await poll.ExecuteAsync(host, "{\"id\":\"task_1\",\"offset\":0,\"limit\":20}");
        Assert.IsTrue(polled.Success);
        StringAssert.Contains(polled.Output, "状态 Completed");
        StringAssert.Contains(polled.Output, "hello\nworld");
        var badLimit = await poll.ExecuteAsync(host, "{\"id\":\"task_1\",\"limit\":9000}");
        Assert.IsFalse(badLimit.Success);
        StringAssert.Contains(badLimit.Output, "limit");
        var unknownTask = await poll.ExecuteAsync(host, "{\"id\":\"missing\"}");
        Assert.IsFalse(unknownTask.Success);
        StringAssert.Contains(unknownTask.Output, "不存在");
        var alreadyDone = await stop.ExecuteAsync(host, "{\"id\":\"task_1\"}");
        Assert.IsTrue(alreadyDone.Success);
        StringAssert.Contains(alreadyDone.Output, "已结束");
    }

    [TestMethod]
    public async Task Terminal_stop_cancels_a_running_background_task()
    {
        using var env = new TempEnv();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runner = new StreamingRunner
        {
            Script = async (token, onLine) =>
            {
                onLine("running");
                started.TrySetResult();
                try { await Task.Delay(Timeout.Infinite, token); }
                catch (OperationCanceledException) { cancelled.TrySetResult(); throw; }
            },
        };
        using var host = new AiToolHost(env.Services, remoteStreamRunner: () => runner);
        var start = new TerminalStartTool();
        var stop = new TerminalStopTool();
        var result = await start.ExecuteAsync(host, "{\"command\":\"sleep 999\"}");
        StringAssert.Contains(result.Output, "task_1");
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        var stopped = await stop.ExecuteAsync(host, "{\"id\":\"task_1\"}");
        Assert.IsTrue(stopped.Success);
        StringAssert.Contains(stopped.Output, "已停止");
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(2));
    }
}

[TestClass]
public sealed class AiExtendedToolTests
{
    private sealed class TempEnv : IDisposable
    {
        public string Dir { get; }
        public AppServices Services { get; }
        public TempEnv()
        {
            Dir = Path.Combine(Path.GetTempPath(), "attoy-ai-ext-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Dir);
            var store = ConfigStore.Open(Path.Combine(Dir, "config.db"));
            var vault = VaultStore.OpenOrCreate(Path.Combine(Dir, "vault.json"), new MemoryKeyStore());
            Services = new AppServices(store, new SettingsService(store), new HostCatalog(store), Dir, vault);
        }
        public void Dispose()
        {
            Services.Dispose();
            try { Directory.Delete(Dir, true); } catch (IOException) { }
        }
    }

    [TestMethod]
    public async Task Sftp_tools_list_read_write_delete_and_reject_unsafe_paths()
    {
        using var env = new TempEnv();
        var root = Path.Combine(env.Dir, "remote");
        Directory.CreateDirectory(root);
        var notes = Path.Combine(root, "notes.txt");
        await File.WriteAllTextAsync(notes, "hello remote");
        var binary = Path.Combine(root, "bin.dat");
        await File.WriteAllBytesAsync(binary, [0x00, 0x01, 0x02]);
        var backend = new LocalFileBackend();
        using var host = new AiToolHost(env.Services, fileBackendProvider: _ => Task.FromResult<IFileBackend?>(backend));
        using var emptyHost = new AiToolHost(env.Services);

        var list = new SftpListTool();
        Assert.AreEqual(AiRiskLevel.Low, list.BaseRisk);
        var listed = await list.ExecuteAsync(host, "{\"path\":" + System.Text.Json.JsonSerializer.Serialize(root) + "}");
        Assert.IsTrue(listed.Success);
        StringAssert.Contains(listed.Output, "notes.txt");
        StringAssert.Contains(listed.Output, "bin.dat");
        var noBackendList = await list.ExecuteAsync(emptyHost, "{}");
        Assert.IsFalse(noBackendList.Success);
        StringAssert.Contains(noBackendList.Output, "没有已连接");

        var read = new SftpReadTool();
        Assert.AreEqual(AiRiskLevel.Low, read.BaseRisk);
        var loaded = await read.ExecuteAsync(host,
            "{\"path\":" + System.Text.Json.JsonSerializer.Serialize(notes) + ",\"maxBytes\":100}");
        Assert.IsTrue(loaded.Success);
        StringAssert.Contains(loaded.Output, "hello remote");
        var tooSmall = await read.ExecuteAsync(host,
            "{\"path\":" + System.Text.Json.JsonSerializer.Serialize(notes) + ",\"maxBytes\":3}");
        Assert.IsFalse(tooSmall.Success);
        StringAssert.Contains(tooSmall.Output, "超过读取上限");
        var directory = await read.ExecuteAsync(host,
            "{\"path\":" + System.Text.Json.JsonSerializer.Serialize(root) + "}");
        Assert.IsFalse(directory.Success);
        StringAssert.Contains(directory.Output, "目录");
        var binaryRead = await read.ExecuteAsync(host,
            "{\"path\":" + System.Text.Json.JsonSerializer.Serialize(binary) + "}");
        Assert.IsTrue(binaryRead.Success);
        StringAssert.Contains(binaryRead.Output, "二进制文件");
        var missingRead = await read.ExecuteAsync(host,
            "{\"path\":" + System.Text.Json.JsonSerializer.Serialize(Path.Combine(root, "missing.txt")) + "}");
        Assert.IsFalse(missingRead.Success);
        StringAssert.Contains(missingRead.Output, "不存在");

        var write = new SftpWriteTool();
        Assert.AreEqual(AiRiskLevel.Medium, write.BaseRisk);
        var target = Path.Combine(root, "new.txt");
        var targetJson = System.Text.Json.JsonSerializer.Serialize(target);
        StringAssert.Contains(write.DescribeImpact("{\"path\":" + targetJson + ",\"content\":\"abc\"}"), target);
        var written = await write.ExecuteAsync(host, "{\"path\":" + targetJson + ",\"content\":\"hello 世界\"}");
        Assert.IsTrue(written.Success);
        Assert.AreEqual("hello 世界", await File.ReadAllTextAsync(target));
        var badContent = await write.ExecuteAsync(host, "{\"path\":" + targetJson + "}");
        Assert.IsFalse(badContent.Success);
        StringAssert.Contains(badContent.Output, "content");

        var delete = new SftpDeleteTool();
        Assert.AreEqual(AiRiskLevel.High, delete.BaseRisk);
        var deleted = await delete.ExecuteAsync(host, "{\"path\":" + targetJson + "}");
        Assert.IsTrue(deleted.Success);
        Assert.IsFalse(File.Exists(target));
        var missingDelete = await delete.ExecuteAsync(host, "{\"path\":" + targetJson + "}");
        Assert.IsFalse(missingDelete.Success);
        StringAssert.Contains(missingDelete.Output, "不存在");
        var rootDelete = await delete.ExecuteAsync(host, "{\"path\":\"/\"}");
        Assert.IsFalse(rootDelete.Success);
        StringAssert.Contains(rootDelete.Output, "根目录");
    }

    [TestMethod]
    public async Task Host_edit_and_settings_set_validate_fields_and_apply_changes()
    {
        using var env = new TempEnv();
        var saved = env.Services.Hosts.Add(new Host { Label = "web", Address = "web.example", User = "deploy", Group = "prod" });
        using var host = new AiToolHost(env.Services);

        var edit = new HostEditTool();
        Assert.AreEqual(AiRiskLevel.High, edit.BaseRisk);
        StringAssert.Contains(edit.DescribeImpact("{\"hostId\":\"" + saved.Id + "\",\"label\":\"x\"}"), "label");
        var edited = await edit.ExecuteAsync(host,
            "{\"hostId\":\"" + saved.Id + "\",\"label\":\"web2\",\"group\":\"edge\",\"tags\":[\"a\",\"b\",\"a\"],\"notes\":\"note\"}");
        Assert.IsTrue(edited.Success);
        var updated = env.Services.Hosts.Get(saved.Id)!;
        Assert.AreEqual("web2", updated.Label);
        Assert.AreEqual("edge", updated.Group);
        Assert.HasCount(2, updated.Tags);
        Assert.AreEqual("note", updated.Notes);
        var missingHost = await edit.ExecuteAsync(host, "{\"hostId\":\"missing\",\"label\":\"x\"}");
        Assert.IsFalse(missingHost.Success);
        StringAssert.Contains(missingHost.Output, "不存在");
        var badTags = await edit.ExecuteAsync(host, "{\"hostId\":\"" + saved.Id + "\",\"tags\":\"not-array\"}");
        Assert.IsFalse(badTags.Success);
        StringAssert.Contains(badTags.Output, "tags");
        var badLabel = await edit.ExecuteAsync(host, "{\"hostId\":\"" + saved.Id + "\",\"label\":123}");
        Assert.IsFalse(badLabel.Success);
        StringAssert.Contains(badLabel.Output, "label");

        var set = new SettingsSetTool();
        Assert.AreEqual(AiRiskLevel.Medium, set.BaseRisk);
        StringAssert.Contains(set.DescribeImpact("{\"key\":\"terminal_scrollback\",\"valueJson\":\"12000\"}"), "terminal_scrollback");
        var changed = await set.ExecuteAsync(host, "{\"key\":\"terminal_scrollback\",\"valueJson\":\"12000\"}");
        Assert.IsTrue(changed.Success);
        Assert.AreEqual(12000, env.Services.Settings.GetInt("terminal_scrollback"));
        var unknownKey = await set.ExecuteAsync(host, "{\"key\":\"no_such_key\",\"valueJson\":\"1\"}");
        Assert.IsFalse(unknownKey.Success);
        StringAssert.Contains(unknownKey.Output, "unknown");
        var invalidJson = await set.ExecuteAsync(host, "{\"key\":\"terminal_scrollback\",\"valueJson\":\"{bad\"}");
        Assert.IsFalse(invalidJson.Success);
        StringAssert.Contains(invalidJson.Output, "JSON");
        var wrongType = await set.ExecuteAsync(host, "{\"key\":\"terminal_scrollback\",\"valueJson\":\"\\\"oops\\\"\"}");
        Assert.IsFalse(wrongType.Success);
        StringAssert.Contains(wrongType.Output, "设置失败");
        var missingValue = await set.ExecuteAsync(host, "{\"key\":\"terminal_scrollback\"}");
        Assert.IsFalse(missingValue.Success);
        StringAssert.Contains(missingValue.Output, "valueJson");
    }
}

[TestClass]
public sealed class AiAuditLogTests
{
    private sealed class TempEnv : IDisposable
    {
        public string Dir { get; }
        public AppServices Services { get; }
        public TempEnv()
        {
            Dir = Path.Combine(Path.GetTempPath(), "attoy-ai-audit-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Dir);
            var store = ConfigStore.Open(Path.Combine(Dir, "config.db"));
            var vault = VaultStore.OpenOrCreate(Path.Combine(Dir, "vault.json"), new MemoryKeyStore());
            Services = new AppServices(store, new SettingsService(store), new HostCatalog(store), Dir, vault);
        }
        public void Dispose()
        {
            Services.Dispose();
            try { Directory.Delete(Dir, true); } catch (IOException) { }
        }
    }

    [TestMethod]
    public void Audit_log_redacts_secrets_hashes_arguments_and_bounds_entries()
    {
        var dir = Path.Combine(Path.GetTempPath(), "attoy-audit-log-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "ai-audit.jsonl");
        try
        {
            var log = new AiAuditLog(path, maxEntries: 3);
            var secretArgs = "{\"command\":\"curl --password=secret token=abc Authorization: Bearer xyz\"}";
            for (var i = 0; i < 5; i++)
                log.Append("tool" + i, AiRiskLevel.High, i % 2 == 0, true, "prod-" + i,
                    i == 0 ? secretArgs : "{\"value\":\"" + i + "\"}", "result password=secret " + i);
            var tail = log.ReadTail(10);
            Assert.HasCount(3, tail);
            Assert.AreEqual("tool2", tail[0].Tool);
            Assert.AreEqual("tool4", tail[^1].Tool);
            Assert.AreEqual(AiRiskLevel.High, tail[0].Risk);
            Assert.IsTrue(tail[0].Approved);
            Assert.IsTrue(tail[0].Executed);
            Assert.AreEqual("prod-2", tail[0].HostLabel);

            var first = new AiAuditLog(path, maxEntries: 10);
            first.Clear();
            first.Append("terminal_exec", AiRiskLevel.Critical, true, true, "prod-1", secretArgs, "out password=secret");
            var entry = first.ReadTail(1)[0];
            Assert.AreEqual("terminal_exec", entry.Tool);
            Assert.AreEqual(AiRiskLevel.Critical, entry.Risk);
            Assert.HasCount(64, entry.ArgumentsDigest);
            Assert.AreEqual(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(secretArgs))).ToLowerInvariant(), entry.ArgumentsDigest);
            Assert.DoesNotContain("secret", entry.ArgumentsPreview);
            Assert.DoesNotContain("abc", entry.ArgumentsPreview);
            Assert.DoesNotContain("xyz", entry.ArgumentsPreview);
            StringAssert.Contains(entry.ArgumentsPreview, "***");
            Assert.DoesNotContain("secret", entry.ResultPreview);
            StringAssert.Contains(entry.ResultPreview, "***");
            first.Clear();
            Assert.IsEmpty(first.ReadTail(10));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    private sealed class ScriptedClient : IAiProviderClient
    {
        private readonly Queue<AiChatResponse> _responses;
        public ScriptedClient(params AiChatResponse[] responses) => _responses = new Queue<AiChatResponse>(responses);
        public Task<AiChatResponse> CompleteAsync(
            AiProvider provider,
            string? apiKey,
            IReadOnlyList<AiChatMessage> messages,
            IReadOnlyList<AiToolDefinition>? tools = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(_responses.Count > 0 ? _responses.Dequeue() : new AiChatResponse("done"));
    }

    private sealed class RejectingPrompt : IAiApprovalPrompt
    {
        public Task<AiApprovalResult> RequestAsync(AiApprovalRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(AiApprovalResult.Reject("拒绝测试"));
    }

    [TestMethod]
    public async Task Agent_runner_audits_approved_low_and_denied_high_tool_calls()
    {
        using var env = new TempEnv();
        var log = new AiAuditLog(Path.Combine(env.Dir, "ai-audit.jsonl"));
        using var host = new AiToolHost(env.Services, hostLabel: () => "prod-1");
        var catalog = new AiToolCatalog([new HostQueryTool(), new TerminalExecTool()]);
        var client = new ScriptedClient(
            new AiChatResponse("", ToolCalls: [new AiToolCall("c1", "host_query", "{\"query\":\"web\"}")]),
            new AiChatResponse("", ToolCalls: [new AiToolCall("c2", "terminal_exec", "{\"command\":\"ls\",\"password\":\"secret\"}")]),
            new AiChatResponse("完成"));
        var runner = new AiAgentRunner(client, catalog, new AiApprovalGate(new RejectingPrompt()), host, log);
        var outcome = await runner.RunAsync(new AiProvider { Id = "p", Name = "o", Endpoint = "https://x/v1", Model = "m" },
            null, [new AiChatMessage("user", "go")]);
        Assert.AreEqual("完成", outcome.FinalText);
        Assert.HasCount(2, outcome.ToolCalls);
        var entries = log.ReadTail(10);
        Assert.HasCount(2, entries);
        Assert.AreEqual("host_query", entries[0].Tool);
        Assert.AreEqual(AiRiskLevel.Low, entries[0].Risk);
        Assert.IsTrue(entries[0].Approved);
        Assert.IsTrue(entries[0].Executed);
        Assert.AreEqual("prod-1", entries[0].HostLabel);
        Assert.AreEqual("terminal_exec", entries[1].Tool);
        Assert.AreEqual(AiRiskLevel.High, entries[1].Risk);
        Assert.IsFalse(entries[1].Approved);
        Assert.IsFalse(entries[1].Executed);
        StringAssert.Contains(entries[1].ResultPreview, "拒绝");
        Assert.DoesNotContain("secret", entries[1].ArgumentsPreview);
    }
}
