using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Attoy.Ai;
using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.Core.Forwards;
using Attoy.Core.Hosts;
using Attoy.Core.Records;
using Attoy.Core.Settings;
using Attoy.Infrastructure.Storage;
using Attoy.Remote;
using Attoy.Security;

namespace Attoy.Tests.Ai;

[TestClass]
public sealed class AiApprovalGateTests
{
    private sealed class RecordingPrompt : IAiApprovalPrompt
    {
        public List<AiApprovalRequest> Requests { get; } = [];
        public Func<AiApprovalRequest, AiApprovalResult> Handler { get; set; } = _ => AiApprovalResult.AllowOnce();

        public Task<AiApprovalResult> RequestAsync(AiApprovalRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return Task.FromResult(Handler(request));
        }
    }

    private static AiApprovalRequest Request(string tool = "terminal_exec", AiRiskLevel risk = AiRiskLevel.High, string args = "{\"command\":\"ls\"}") =>
        new(tool, "描述", args, risk, "prod-1", "影响说明");

    [TestMethod]
    public async Task Low_risk_auto_allows_without_prompt_and_invalid_json_is_rejected()
    {
        var prompt = new RecordingPrompt();
        var gate = new AiApprovalGate(prompt);
        var low = await gate.EvaluateAsync(Request("host_query", AiRiskLevel.Low, "{\"query\":\"web\"}"));
        Assert.IsTrue(low.Approved);
        Assert.AreEqual("{\"query\":\"web\"}", low.ArgumentsJson);
        Assert.IsEmpty(prompt.Requests);

        var invalid = await gate.EvaluateAsync(Request("host_query", AiRiskLevel.Low, "[]"));
        Assert.IsFalse(invalid.Approved);
        StringAssert.Contains(invalid.Reason, "JSON");
        var broken = await gate.EvaluateAsync(Request("host_query", AiRiskLevel.Low, "{oops"));
        Assert.IsFalse(broken.Approved);
        StringAssert.Contains(broken.Reason, "合法 JSON");
    }

    [TestMethod]
    public async Task High_risk_prompts_allows_for_session_caches_and_reject_or_missing_prompt_denies()
    {
        var prompt = new RecordingPrompt { Handler = _ => AiApprovalResult.AllowOnce() };
        var gate = new AiApprovalGate(prompt);
        var first = await gate.EvaluateAsync(Request());
        Assert.IsTrue(first.Approved);
        Assert.HasCount(1, prompt.Requests);
        Assert.AreEqual("prod-1", prompt.Requests[0].HostLabel);
        Assert.AreEqual("影响说明", prompt.Requests[0].Impact);

        prompt.Handler = _ => AiApprovalResult.AllowForSession();
        var second = await gate.EvaluateAsync(Request());
        Assert.IsTrue(second.Approved);
        Assert.HasCount(2, prompt.Requests);
        CollectionAssert.Contains(gate.SessionAllowedTools.ToList(), "terminal_exec");

        var cached = await gate.EvaluateAsync(Request("terminal_exec", AiRiskLevel.High, "{\"command\":\"pwd\"}"));
        Assert.IsTrue(cached.Approved);
        Assert.AreEqual("{\"command\":\"pwd\"}", cached.ArgumentsJson);
        Assert.HasCount(2, prompt.Requests);

        gate.ResetSessionAllowances();
        prompt.Handler = _ => AiApprovalResult.Reject("不要");
        var rejected = await gate.EvaluateAsync(Request());
        Assert.IsFalse(rejected.Approved);
        StringAssert.Contains(rejected.Reason, "不要");
        Assert.HasCount(3, prompt.Requests);

        var noPrompt = new AiApprovalGate();
        var denied = await noPrompt.EvaluateAsync(Request());
        Assert.IsFalse(denied.Approved);
        StringAssert.Contains(denied.Reason, "审批");
    }

    [TestMethod]
    public async Task Edit_and_allow_uses_valid_edited_arguments_and_rejects_invalid_edits()
    {
        var prompt = new RecordingPrompt
        {
            Handler = _ => AiApprovalResult.EditAndAllow("{\"command\":\"date\"}"),
        };
        var gate = new AiApprovalGate(prompt);
        var allowed = await gate.EvaluateAsync(Request());
        Assert.IsTrue(allowed.Approved);
        Assert.AreEqual("{\"command\":\"date\"}", allowed.ArgumentsJson);

        prompt.Handler = _ => AiApprovalResult.EditAndAllow("not-json");
        var bad = await gate.EvaluateAsync(Request());
        Assert.IsFalse(bad.Approved);
        StringAssert.Contains(bad.Reason, "合法 JSON");
        prompt.Handler = _ => AiApprovalResult.EditAndAllow("[1,2]");
        var notObject = await gate.EvaluateAsync(Request());
        Assert.IsFalse(notObject.Approved);
        StringAssert.Contains(notObject.Reason, "对象");
        prompt.Handler = _ => new AiApprovalResult(AiApprovalDecision.EditAndAllow, null);
        var empty = await gate.EvaluateAsync(Request());
        Assert.IsFalse(empty.Approved);
        StringAssert.Contains(empty.Reason, "为空");
    }

    [TestMethod]
    public async Task Critical_requires_exact_confirmation_phrase_and_refuses_always_allow()
    {
        var prompt = new RecordingPrompt
        {
            Handler = _ => new AiApprovalResult(AiApprovalDecision.AllowOnce, null, "wrong"),
        };
        var gate = new AiApprovalGate(prompt);
        var request = Request("critical_tool", AiRiskLevel.Critical, "{\"command\":\"rm -rf /\"}");
        Assert.AreEqual(AiApprovalGate.CriticalConfirmationText, request.RequiredConfirmationText);

        var wrong = await gate.EvaluateAsync(request);
        Assert.IsFalse(wrong.Approved);
        StringAssert.Contains(wrong.Reason, "确认文字");
        Assert.HasCount(1, prompt.Requests);
        Assert.AreEqual(AiRiskLevel.Critical, prompt.Requests[0].Risk);
        Assert.AreEqual(AiApprovalGate.CriticalConfirmationText, prompt.Requests[0].RequiredConfirmationText);

        prompt.Handler = _ => AiApprovalResult.AllowForSession();
        var always = await gate.EvaluateAsync(request);
        Assert.IsFalse(always.Approved);
        StringAssert.Contains(always.Reason, "始终允许");
        Assert.IsEmpty(gate.SessionAllowedTools);

        prompt.Handler = _ => new AiApprovalResult(AiApprovalDecision.AllowOnce, null, AiApprovalGate.CriticalConfirmationText);
        var ok = await gate.EvaluateAsync(request);
        Assert.IsTrue(ok.Approved);
        Assert.HasCount(3, prompt.Requests);

        var again = await gate.EvaluateAsync(request);
        Assert.IsTrue(again.Approved);
        Assert.HasCount(4, prompt.Requests); // critical is never cached as always-allow
        Assert.IsEmpty(gate.SessionAllowedTools);
    }
}

[TestClass]
public sealed class AiProviderToolProtocolTests
{
    private sealed class CaptureHandler : HttpMessageHandler
    {
        private readonly string _responseBody;
        public CaptureHandler(string responseBody) => _responseBody = responseBody;
        public string? Body { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(_responseBody, Encoding.UTF8, "application/json"),
            };
        }
    }

    [TestMethod]
    public async Task OpenAi_tool_protocol_sends_tools_tool_messages_and_parses_tool_calls()
    {
        var handler = new CaptureHandler("""
            {"choices":[{"message":{"role":"assistant","content":null,"tool_calls":[{"id":"call_1","type":"function","function":{"name":"host_query","arguments":"{\"query\":\"web\"}"}}]}}]}
            """);
        var client = new HttpAiProviderClient(new HttpClient(handler));
        var provider = new AiProvider { Id = "p", Name = "o", Endpoint = "https://api.example.com/v1", Model = "gpt-x" };
        var messages = new List<AiChatMessage>
        {
            new("system", "sys"),
            new("user", "find web"),
            new("assistant", "", ToolCalls: [new AiToolCall("call_0", "host_query", "{}")]),
            new("tool", "prod-web", ToolCallId: "call_0", ToolName: "host_query"),
        };
        var tools = new List<AiToolDefinition>
        {
            new("host_query", "query hosts", "{\"type\":\"object\",\"properties\":{\"query\":{\"type\":\"string\"}}}"),
        };
        var response = await client.CompleteAsync(provider, "sk-test", messages, tools);
        Assert.AreEqual(string.Empty, response.Content);
        Assert.HasCount(1, response.ToolCalls!);
        Assert.AreEqual("call_1", response.ToolCalls![0].Id);
        Assert.AreEqual("host_query", response.ToolCalls[0].Name);
        StringAssert.Contains(response.ToolCalls[0].ArgumentsJson, "\"query\":\"web\"");
        Assert.IsNotNull(handler.Body);
        StringAssert.Contains(handler.Body, "\"tools\":");
        StringAssert.Contains(handler.Body, "\"name\":\"host_query\"");
        StringAssert.Contains(handler.Body, "\"parameters\":");
        StringAssert.Contains(handler.Body, "\"tool_calls\":");
        StringAssert.Contains(handler.Body, "\"tool_call_id\":\"call_0\"");
        StringAssert.Contains(handler.Body, "\"role\":\"tool\"");
        StringAssert.Contains(handler.Body, "\"content\":\"prod-web\"");
    }

    [TestMethod]
    public async Task Anthropic_tool_protocol_uses_tool_use_and_tool_result_blocks_and_parses_tool_calls()
    {
        var handler = new CaptureHandler("""
            {"content":[{"type":"text","text":"checking"},{"type":"tool_use","id":"toolu_1","name":"terminal_exec","input":{"command":"uptime"}}],"usage":{"input_tokens":7,"output_tokens":3}}
            """);
        var client = new HttpAiProviderClient(new HttpClient(handler));
        var provider = new AiProvider { Id = "p", Name = "a", Kind = AiProviderKind.Anthropic, Endpoint = "https://api.anthropic.com", Model = "claude-x" };
        var messages = new List<AiChatMessage>
        {
            new("system", "sys"),
            new("user", "run uptime"),
            new("assistant", "calling", ToolCalls: [new AiToolCall("call_0", "terminal_exec", "{\"command\":\"whoami\"}")]),
            new("tool", "root", ToolCallId: "call_0", ToolName: "terminal_exec"),
            new("tool", "result2", ToolCallId: "call_9", ToolName: "host_query"),
        };
        var tools = new List<AiToolDefinition>
        {
            new("terminal_exec", "exec", "{\"type\":\"object\",\"properties\":{\"command\":{\"type\":\"string\"}}}"),
        };
        var response = await client.CompleteAsync(provider, "sk-ant", messages, tools);
        Assert.AreEqual("checking", response.Content);
        Assert.HasCount(1, response.ToolCalls!);
        Assert.AreEqual("toolu_1", response.ToolCalls![0].Id);
        Assert.AreEqual("terminal_exec", response.ToolCalls[0].Name);
        StringAssert.Contains(response.ToolCalls[0].ArgumentsJson, "uptime");
        Assert.AreEqual(7, response.PromptTokens);
        Assert.AreEqual(3, response.CompletionTokens);
        Assert.IsNotNull(handler.Body);
        StringAssert.Contains(handler.Body, "\"input_schema\":");
        StringAssert.Contains(handler.Body, "\"type\":\"tool_use\"");
        StringAssert.Contains(handler.Body, "\"type\":\"tool_result\"");
        StringAssert.Contains(handler.Body, "\"tool_use_id\":\"call_0\"");
        StringAssert.Contains(handler.Body, "\"tool_use_id\":\"call_9\"");
        StringAssert.Contains(handler.Body, "\"input\":{\"command\":\"whoami\"}");
    }
}

[TestClass]
public sealed class AiToolTests
{
    private sealed class TempEnv : IDisposable
    {
        public string Dir { get; }
        public AppServices Services { get; }
        public TempEnv()
        {
            Dir = Path.Combine(Path.GetTempPath(), "attoy-ai-tools-" + Guid.NewGuid().ToString("N"));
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

    private sealed class FakeExecutor : IRemoteCommandExecutor
    {
        public List<string> Commands { get; } = [];
        public Func<string, RemoteCommandResult> Handler { get; set; } = _ => new RemoteCommandResult(0, "ok\n", "", false);
        public Task<RemoteCommandResult> RunAsync(string command, int maxOutputBytes, CancellationToken cancellationToken = default)
        {
            Commands.Add(command);
            return Task.FromResult(Handler(command));
        }
    }

    [TestMethod]
    public async Task Low_risk_tools_query_hosts_settings_and_forwards()
    {
        using var env = new TempEnv();
        var hostRecord = env.Services.Hosts.Add(new Host
        {
            Label = "prod-web", Address = "web.example", User = "deploy", Group = "prod", Tags = ["edge"],
        });
        env.Services.Forwards.Add(new ForwardRule
        {
            Name = "db tunnel", HostId = hostRecord.Id, Type = ForwardType.Local,
            BindAddress = "127.0.0.1", BindPort = 15432, TargetHost = "db.internal", TargetPort = 5432,
        });
        var host = new AiToolHost(env.Services);
        var catalog = new AiToolCatalog([new HostQueryTool(), new SettingsSearchTool(), new ForwardListTool(), new TerminalExecTool()]);

        Assert.IsTrue(catalog.TryGet("host_query", out var hostQuery));
        var hosts = await hostQuery.ExecuteAsync(host, "{\"query\":\"deploy\"}");
        Assert.IsTrue(hosts.Success);
        StringAssert.Contains(hosts.Output, "prod-web");
        StringAssert.Contains(hosts.Output, "deploy@web.example:22");
        StringAssert.Contains(hosts.Output, "标签 edge");
        var none = await hostQuery.ExecuteAsync(host, "{\"query\":\"missing\"}");
        StringAssert.Contains(none.Output, "没有匹配");
        var bad = await hostQuery.ExecuteAsync(host, "[1]");
        Assert.IsFalse(bad.Success);
        StringAssert.Contains(bad.Output, "JSON");

        Assert.IsTrue(catalog.TryGet("settings_search", out var settings));
        var found = await settings.ExecuteAsync(host, "{\"query\":\"terminal_scrollback\"}");
        Assert.IsTrue(found.Success);
        StringAssert.Contains(found.Output, "terminal_scrollback");
        StringAssert.Contains(found.Output, "5000");

        Assert.IsTrue(catalog.TryGet("forward_list", out var forwards));
        var list = await forwards.ExecuteAsync(host, "{}");
        Assert.IsTrue(list.Success);
        StringAssert.Contains(list.Output, "db tunnel");
        StringAssert.Contains(list.Output, "127.0.0.1:15432");
        StringAssert.Contains(list.Output, "db.internal:5432");

        Assert.AreEqual(AiRiskLevel.Low, hostQuery.BaseRisk);
        Assert.AreEqual(AiRiskLevel.Low, settings.BaseRisk);
        Assert.AreEqual(AiRiskLevel.Low, forwards.BaseRisk);
        Assert.HasCount(4, catalog.Definitions);
    }

    [TestMethod]
    public async Task Terminal_exec_tool_uses_bounded_executor_risk_classifier_and_errors()
    {
        using var env = new TempEnv();
        var executor = new FakeExecutor();
        var host = new AiToolHost(env.Services, () => executor, () => "prod-1");
        var tool = new TerminalExecTool();
        Assert.AreEqual(AiRiskLevel.High, tool.BaseRisk);
        Assert.AreEqual(AiRiskLevel.High, tool.AssessRisk("{\"command\":\"echo hi\"}"));
        Assert.AreEqual(AiRiskLevel.Critical, tool.AssessRisk("{\"command\":\"rm -rf /\"}"));
        StringAssert.Contains(tool.DescribeImpact("{\"command\":\"echo hi\"}"), "echo hi");

        var ok = await tool.ExecuteAsync(host, "{\"command\":\"echo hi\"}");
        Assert.IsTrue(ok.Success);
        StringAssert.Contains(ok.Output, "exit=0");
        StringAssert.Contains(ok.Output, "ok");
        Assert.HasCount(1, executor.Commands);
        Assert.AreEqual("echo hi", executor.Commands[0]);

        executor.Handler = _ => new RemoteCommandResult(1, "stdout-line\n", "stderr-line\n", false);
        var failed = await tool.ExecuteAsync(host, "{\"command\":\"false\"}");
        Assert.IsFalse(failed.Success);
        StringAssert.Contains(failed.Output, "exit=1");
        StringAssert.Contains(failed.Output, "stderr-line");

        executor.Handler = _ => new RemoteCommandResult(0, new string('x', 15000), "", false);
        var longOutput = await tool.ExecuteAsync(host, "{\"command\":\"yes\"}");
        Assert.IsTrue(longOutput.Success);
        Assert.IsTrue(longOutput.Truncated);
        StringAssert.Contains(longOutput.Output, "输出已截断");

        var missing = await tool.ExecuteAsync(host, "{}");
        Assert.IsFalse(missing.Success);
        StringAssert.Contains(missing.Output, "command");
        var invalid = await tool.ExecuteAsync(host, "{bad");
        Assert.IsFalse(invalid.Success);
        var noSession = await tool.ExecuteAsync(new AiToolHost(env.Services), "{\"command\":\"ls\"}");
        Assert.IsFalse(noSession.Success);
        StringAssert.Contains(noSession.Output, "没有已连接");
    }
}

[TestClass]
public sealed class AiAgentRunnerTests
{
    private sealed class TempEnv : IDisposable
    {
        public string Dir { get; }
        public AppServices Services { get; }
        public TempEnv()
        {
            Dir = Path.Combine(Path.GetTempPath(), "attoy-ai-agent-" + Guid.NewGuid().ToString("N"));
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

    private sealed class FakeExecutor : IRemoteCommandExecutor
    {
        public List<string> Commands { get; } = [];
        public RemoteCommandResult Result { get; set; } = new(0, "executed\n", "", false);
        public Task<RemoteCommandResult> RunAsync(string command, int maxOutputBytes, CancellationToken cancellationToken = default)
        {
            Commands.Add(command);
            return Task.FromResult(Result);
        }
    }

    private sealed class ScriptedClient : IAiProviderClient
    {
        private readonly Queue<AiChatResponse> _responses;
        public ScriptedClient(params AiChatResponse[] responses) => _responses = new Queue<AiChatResponse>(responses);
        public List<IReadOnlyList<AiChatMessage>> Requests { get; } = [];
        public IReadOnlyList<AiToolDefinition>? LastTools { get; private set; }
        public Task<AiChatResponse> CompleteAsync(
            AiProvider provider,
            string? apiKey,
            IReadOnlyList<AiChatMessage> messages,
            IReadOnlyList<AiToolDefinition>? tools = null,
            CancellationToken cancellationToken = default)
        {
            Requests.Add(messages.Select(m => m with { ToolCalls = m.ToolCalls?.ToList() }).ToList());
            LastTools = tools;
            if (_responses.Count == 0) return Task.FromResult(new AiChatResponse("done"));
            return Task.FromResult(_responses.Dequeue());
        }
    }

    private sealed class Prompt : IAiApprovalPrompt
    {
        public List<AiApprovalRequest> Requests { get; } = [];
        public Func<AiApprovalRequest, AiApprovalResult> Handler { get; set; } = _ => AiApprovalResult.AllowOnce();
        public Task<AiApprovalResult> RequestAsync(AiApprovalRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return Task.FromResult(Handler(request));
        }
    }

    private static AiProvider Provider => new() { Id = "p", Name = "o", Endpoint = "https://api.example.com/v1", Model = "m" };

    [TestMethod]
    public async Task Runner_calls_low_risk_tool_sends_result_back_and_returns_final_answer()
    {
        using var env = new TempEnv();
        env.Services.Hosts.Add(new Host { Label = "prod-web", Address = "web.example", User = "deploy" });
        var host = new AiToolHost(env.Services, () => null, () => "prod-1");
        var catalog = new AiToolCatalog([new HostQueryTool(), new TerminalExecTool()]);
        var prompt = new Prompt();
        var gate = new AiApprovalGate(prompt);
        var client = new ScriptedClient(
            new AiChatResponse("", ToolCalls: [new AiToolCall("c1", "host_query", "{\"query\":\"web\"}")]),
            new AiChatResponse("完成：找到 prod-web"));
        var runner = new AiAgentRunner(client, catalog, gate, host);
        var events = new List<AiAgentEvent>();
        var conversation = new List<AiChatMessage>
        {
            new("system", "sys"),
            new("user", "哪些主机可用？"),
        };
        var outcome = await runner.RunAsync(Provider, "sk", conversation, events.Add);
        Assert.AreEqual("完成：找到 prod-web", outcome.FinalText);
        Assert.IsFalse(outcome.Stopped);
        Assert.HasCount(1, outcome.ToolCalls);
        Assert.IsTrue(outcome.ToolCalls[0].Approved);
        Assert.IsTrue(outcome.ToolCalls[0].Executed);
        StringAssert.Contains(outcome.ToolCalls[0].ResultPreview, "prod-web");
        Assert.HasCount(3, outcome.AddedMessages);
        Assert.AreEqual("assistant", outcome.AddedMessages[0].Role);
        Assert.AreEqual("tool", outcome.AddedMessages[1].Role);
        Assert.AreEqual("c1", outcome.AddedMessages[1].ToolCallId);
        StringAssert.Contains(outcome.AddedMessages[1].Content, "prod-web");
        Assert.AreEqual("assistant", outcome.AddedMessages[2].Role);
        Assert.HasCount(2, client.Requests);
        Assert.IsNotNull(client.LastTools);
        Assert.HasCount(2, client.LastTools!);
        Assert.IsEmpty(prompt.Requests);
        Assert.IsTrue(events.Any(e => e.Kind == AiAgentEventKind.ToolRequested));
        Assert.IsTrue(events.Any(e => e.Kind == AiAgentEventKind.ToolApproved));
        Assert.IsTrue(events.Any(e => e.Kind == AiAgentEventKind.ToolCompleted));
        Assert.IsTrue(client.Requests[1].Any(m => m.Role == "tool" && m.ToolCallId == "c1"));
        Assert.IsTrue(client.Requests[1].Any(m => m.Role == "assistant" && m.ToolCalls is { Count: 1 }));
    }

    [TestMethod]
    public async Task Runner_blocks_critical_terminal_command_without_confirmation_and_executes_when_confirmed()
    {
        using var env = new TempEnv();
        var executor = new FakeExecutor();
        var host = new AiToolHost(env.Services, () => executor, () => "prod-1");
        var catalog = new AiToolCatalog([new TerminalExecTool()]);
        var dangerous = new AiChatResponse("", ToolCalls: [new AiToolCall("c1", "terminal_exec", "{\"command\":\"rm -rf /\"}")]);

        var prompt = new Prompt { Handler = _ => AiApprovalResult.Reject("不要执行") };
        var rejected = await new AiAgentRunner(
            new ScriptedClient(dangerous, new AiChatResponse("已停止")), catalog, new AiApprovalGate(prompt), host)
            .RunAsync(Provider, null, [new AiChatMessage("user", "clean")]);
        Assert.AreEqual("已停止", rejected.FinalText);
        Assert.HasCount(1, rejected.ToolCalls);
        Assert.IsFalse(rejected.ToolCalls[0].Approved);
        Assert.IsFalse(rejected.ToolCalls[0].Executed);
        Assert.IsEmpty(executor.Commands);
        Assert.HasCount(1, prompt.Requests);
        Assert.AreEqual(AiRiskLevel.Critical, prompt.Requests[0].Risk);
        Assert.AreEqual(AiApprovalGate.CriticalConfirmationText, prompt.Requests[0].RequiredConfirmationText);
        StringAssert.Contains(rejected.AddedMessages[1].Content, "未获批准");
        StringAssert.Contains(rejected.AddedMessages[1].Content, "不要执行");

        var wrongPrompt = new Prompt
        {
            Handler = _ => new AiApprovalResult(AiApprovalDecision.AllowOnce, null, "ok"),
        };
        var wrong = await new AiAgentRunner(
            new ScriptedClient(dangerous, new AiChatResponse("已停止")), catalog, new AiApprovalGate(wrongPrompt), host)
            .RunAsync(Provider, null, [new AiChatMessage("user", "clean")]);
        Assert.IsFalse(wrong.ToolCalls[0].Approved);
        Assert.IsEmpty(executor.Commands);
        StringAssert.Contains(wrong.AddedMessages[1].Content, "确认文字");

        var confirmPrompt = new Prompt
        {
            Handler = _ => new AiApprovalResult(AiApprovalDecision.AllowOnce, null, AiApprovalGate.CriticalConfirmationText),
        };
        var confirmed = await new AiAgentRunner(
            new ScriptedClient(dangerous, new AiChatResponse("已清理")), catalog, new AiApprovalGate(confirmPrompt), host)
            .RunAsync(Provider, null, [new AiChatMessage("user", "clean")]);
        Assert.IsTrue(confirmed.ToolCalls[0].Approved);
        Assert.IsTrue(confirmed.ToolCalls[0].Executed);
        Assert.AreEqual(AiRiskLevel.Critical, confirmed.ToolCalls[0].Risk);
        Assert.HasCount(1, executor.Commands);
        Assert.AreEqual("rm -rf /", executor.Commands[0]);
        StringAssert.Contains(confirmed.AddedMessages[1].Content, "executed");
        StringAssert.Contains(confirmed.FinalText, "已清理");
    }

    [TestMethod]
    public async Task Runner_handles_unknown_tool_failure_and_step_budget()
    {
        using var env = new TempEnv();
        var host = new AiToolHost(env.Services, () => null, () => "prod-1");
        var catalog = new AiToolCatalog([new HostQueryTool()]);
        var prompt = new Prompt();
        var unknownClient = new ScriptedClient(
            new AiChatResponse("", ToolCalls: [new AiToolCall("u1", "nope", "{}")]),
            new AiChatResponse("结束"));
        var unknownRunner = new AiAgentRunner(unknownClient, catalog, new AiApprovalGate(prompt), host);
        var events = new List<AiAgentEvent>();
        var unknown = await unknownRunner.RunAsync(Provider, null, [new AiChatMessage("user", "x")], events.Add);
        Assert.AreEqual("结束", unknown.FinalText);
        Assert.IsFalse(unknown.ToolCalls[0].Approved);
        Assert.IsFalse(unknown.ToolCalls[0].Executed);
        StringAssert.Contains(unknown.AddedMessages[1].Content, "未知工具");
        Assert.IsEmpty(prompt.Requests);
        Assert.IsTrue(events.Any(e => e.Kind == AiAgentEventKind.ToolFailed));

        var loopClient = new ScriptedClient(
            new AiChatResponse("", ToolCalls: [new AiToolCall("c1", "host_query", "{}")]),
            new AiChatResponse("", ToolCalls: [new AiToolCall("c2", "host_query", "{}")]),
            new AiChatResponse("", ToolCalls: [new AiToolCall("c3", "host_query", "{}")]));
        var loopRunner = new AiAgentRunner(loopClient, catalog, new AiApprovalGate(), host, maxSteps: 2);
        var loop = await loopRunner.RunAsync(Provider, null, [new AiChatMessage("user", "loop")]);
        Assert.IsTrue(loop.Stopped);
        StringAssert.Contains(loop.FinalText, "最大工具调用步数");
        Assert.HasCount(2, loopClient.Requests);
        Assert.HasCount(2, loop.ToolCalls);
    }
}

[TestClass]
public sealed class AiAssistantAgentModeTests
{
    private sealed class TempEnv : IDisposable
    {
        public string Dir { get; }
        public ConfigStore Store { get; }
        public VaultStore Vault { get; }
        public AiProviderCatalog Providers { get; }
        public AiProvider Provider { get; }
        public AppServices Services { get; }
        public TempEnv()
        {
            Dir = Path.Combine(Path.GetTempPath(), "attoy-ai-vm-agent-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Dir);
            Store = ConfigStore.Open(Path.Combine(Dir, "config.db"));
            Vault = VaultStore.OpenOrCreate(Path.Combine(Dir, "vault.json"), new MemoryKeyStore());
            Providers = new AiProviderCatalog(Store);
            Provider = Providers.Add(new AiProvider { Name = "test", Endpoint = "https://x.test/v1", Model = "m" });
            Vault.SetSecret(Provider.ApiKeyVaultName, "sk-secret");
            Services = new AppServices(Store, new SettingsService(Store), new HostCatalog(Store), Dir, Vault);
        }
        public void Dispose()
        {
            Services.Dispose();
            try { Directory.Delete(Dir, true); } catch (IOException) { }
        }
    }

    private sealed class AllowPrompt : IAiApprovalPrompt
    {
        public Task<AiApprovalResult> RequestAsync(AiApprovalRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(AiApprovalResult.AllowOnce());
    }

    private sealed class ScriptedClient : IAiProviderClient
    {
        private readonly Queue<AiChatResponse> _responses;
        public ScriptedClient(params AiChatResponse[] responses) => _responses = new Queue<AiChatResponse>(responses);
        public List<IReadOnlyList<AiChatMessage>> Requests { get; } = [];
        public List<IReadOnlyList<AiToolDefinition>?> Tools { get; } = [];
        public Exception? Throw { get; set; }
        public Task<AiChatResponse> CompleteAsync(
            AiProvider provider,
            string? apiKey,
            IReadOnlyList<AiChatMessage> messages,
            IReadOnlyList<AiToolDefinition>? tools = null,
            CancellationToken cancellationToken = default)
        {
            Requests.Add(messages.Select(m => m with { ToolCalls = m.ToolCalls?.ToList() }).ToList());
            Tools.Add(tools);
            if (Throw is not null) return Task.FromException<AiChatResponse>(Throw);
            return Task.FromResult(_responses.Count > 0 ? _responses.Dequeue() : new AiChatResponse("ok"));
        }
    }

    [TestMethod]
    public async Task Mode_switch_requires_confirmation_and_agent_flow_runs_tools_with_history()
    {
        using var env = new TempEnv();
        env.Services.Hosts.Add(new Host { Label = "prod-web", Address = "web.example", User = "deploy" });
        var client = new ScriptedClient(
            new AiChatResponse("", ToolCalls: [new AiToolCall("c1", "host_query", "{\"query\":\"web\"}")]),
            new AiChatResponse("完成：prod-web 可用"),
            new AiChatResponse("继续回答"));
        var host = new AiToolHost(env.Services, () => null, () => "prod-1");
        var catalog = new AiToolCatalog([new HostQueryTool()]);
        var runner = new AiAgentRunner(client, catalog, new AiApprovalGate(new AllowPrompt()), host);
        var vm = new AiAssistantViewModel(env.Providers, env.Vault, client, () => "$ pwd\n/home/deploy", runner);

        Assert.AreEqual("ask", vm.SelectedMode!.Value);
        Assert.IsFalse(vm.IsAgentMode);
        vm.SelectedMode = vm.ModeOptions.First(o => o.Value == "agent");
        Assert.IsTrue(vm.IsAgentSwitchConfirming);
        Assert.IsFalse(vm.IsAgentMode);
        vm.InputText = "查主机";
        await vm.SendCommand.ExecuteAsync(null);
        StringAssert.Contains(vm.StatusMessage, "请先确认");
        Assert.IsEmpty(vm.Messages);

        vm.ConfirmAgentModeCommand.Execute(null);
        Assert.IsTrue(vm.IsAgentMode);
        Assert.IsFalse(vm.IsAgentSwitchConfirming);
        StringAssert.Contains(vm.ContextStatus, "工具");
        Assert.HasCount(2, vm.ModeOptions);
        vm.InputText = "查主机";
        await vm.SendCommand.ExecuteAsync(null);
        Assert.IsFalse(vm.HasStatus && vm.StatusMessage.Contains("失败"), vm.StatusMessage);
        Assert.HasCount(3, vm.Messages);
        Assert.AreEqual("user", vm.Messages[0].Role);
        Assert.AreEqual("tool", vm.Messages[1].Role);
        StringAssert.Contains(vm.Messages[1].Content, "prod-web");
        Assert.AreEqual("assistant", vm.Messages[2].Role);
        StringAssert.Contains(vm.Messages[2].Content, "完成");
        StringAssert.Contains(vm.StatusMessage, "Agent 完成");
        StringAssert.Contains(vm.StatusMessage, "工具调用 1 次");
        Assert.IsNotNull(client.Tools[0]);
        Assert.HasCount(1, client.Tools[0]!);
        StringAssert.Contains(client.Requests[0][0].Content, "Agent mode");
        StringAssert.Contains(client.Requests[0][0].Content, "/home/deploy");

        vm.InputText = "继续";
        await vm.SendCommand.ExecuteAsync(null);
        Assert.HasCount(5, vm.Messages);
        StringAssert.Contains(vm.Messages[^1].Content, "继续回答");
        Assert.HasCount(3, client.Requests);
        var secondRequest = client.Requests[2];
        Assert.IsTrue(secondRequest.Any(m => m.Role == "tool" && m.Content.Contains("prod-web")));
        Assert.IsTrue(secondRequest.Any(m => m.Role == "assistant" && m.Content.Contains("完成")));
        vm.ClearCommand.Execute(null);
        Assert.IsEmpty(vm.Messages);
    }

    [TestMethod]
    public async Task Mode_cancel_resets_and_agent_errors_show_error_bubble()
    {
        using var env = new TempEnv();
        var client = new ScriptedClient();
        var vm = new AiAssistantViewModel(env.Providers, env.Vault, client, null, null);
        vm.SelectedMode = vm.ModeOptions.First(o => o.Value == "agent");
        Assert.IsTrue(vm.IsAgentSwitchConfirming);
        vm.CancelAgentModeCommand.Execute(null);
        Assert.AreEqual("ask", vm.SelectedMode!.Value);
        Assert.IsFalse(vm.IsAgentSwitchConfirming);
        Assert.IsFalse(vm.IsAgentMode);

        var errorClient = new ScriptedClient { Throw = new AiProviderException("agent boom", 500) };
        var host = new AiToolHost(env.Services);
        var runner = new AiAgentRunner(errorClient, new AiToolCatalog([new HostQueryTool()]), new AiApprovalGate(), host);
        var agentVm = new AiAssistantViewModel(env.Providers, env.Vault, errorClient, null, runner);
        agentVm.SelectedMode = agentVm.ModeOptions.First(o => o.Value == "agent");
        agentVm.ConfirmAgentModeCommand.Execute(null);
        agentVm.InputText = "hello";
        await agentVm.SendCommand.ExecuteAsync(null);
        Assert.AreEqual("error", agentVm.Messages[^1].Role);
        StringAssert.Contains(agentVm.Messages[^1].Content, "agent boom");
        StringAssert.Contains(agentVm.StatusMessage, "失败");

        var noRunnerVm = new AiAssistantViewModel(env.Providers, env.Vault, client, null, null);
        noRunnerVm.SelectedMode = noRunnerVm.ModeOptions.First(o => o.Value == "agent");
        noRunnerVm.ConfirmAgentModeCommand.Execute(null);
        noRunnerVm.InputText = "hello";
        await noRunnerVm.SendCommand.ExecuteAsync(null);
        StringAssert.Contains(noRunnerVm.StatusMessage, "不可用");
        Assert.IsEmpty(noRunnerVm.Messages);
    }
}
