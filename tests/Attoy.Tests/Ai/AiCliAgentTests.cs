using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Attoy.Ai;
using Attoy.App.Services;
using Attoy.Core.Hosts;
using Attoy.Core.Settings;
using Attoy.Infrastructure.Storage;
using Attoy.Mcp;

namespace Attoy.Tests.Ai;

[TestClass]
public sealed class AiCliAgentTests
{
    private sealed class FakeNamedTool : AiTool
    {
        private readonly string _name;
        private readonly AiRiskLevel _risk;
        private readonly string _output;
        public FakeNamedTool(string name, AiRiskLevel risk, string output) { _name = name; _risk = risk; _output = output; }
        public override string Name => _name;
        public override string Description => "fake " + _name;
        public override string ParametersJsonSchema => "{\"type\":\"object\"}";
        public override AiRiskLevel BaseRisk => _risk;
        public override Task<AiToolExecutionResult> ExecuteAsync(AiToolHost host, string argumentsJson, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AiToolExecutionResult(true, _output));
    }

    private sealed class ScriptedPrompt : IAiApprovalPrompt
    {
        private readonly Func<int, AiApprovalResult> _decide;
        private int _calls;
        public ScriptedPrompt(Func<int, AiApprovalResult> decide) => _decide = decide;
        public int Calls => Volatile.Read(ref _calls);
        public Task<AiApprovalResult> RequestAsync(AiApprovalRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(_decide(Interlocked.Increment(ref _calls)));
    }

    private static string CreateTempDirectory(string prefix)
    {
        var dir = Path.Combine(Path.GetTempPath(), prefix + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [TestMethod]
    public async Task Adapter_includes_web_tools_and_approves_first_web_call_once_per_run()
    {
        var temp = CreateTempDirectory("attoy-cli-web-gate");
        using var store = ConfigStore.Open(Path.Combine(temp, "config.db"));
        var settings = new SettingsService(store);
        var services = new AppServices(store, settings, new HostCatalog(store), temp);
        var host = new AiToolHost(services);
        try
        {
            var catalog = new AiToolCatalog(
            [
                new FakeNamedTool("web_search", AiRiskLevel.Medium, "search:ok"),
                new FakeNamedTool("web_fetch", AiRiskLevel.Medium, "fetch:ok"),
                new FakeNamedTool("read", AiRiskLevel.Low, "read:ok"),
                new FakeNamedTool("write", AiRiskLevel.Medium, "write:ok"),
            ]);
            var prompt = new ScriptedPrompt(_ => AiApprovalResult.AllowOnce());
            var events = new ConcurrentQueue<AiAgentEvent>();
            var audit = new AiAuditLog(Path.Combine(temp, "audit.jsonl"));
            var adapter = new McpToolHandlerAdapter(
                catalog, host, new AiApprovalGate(prompt), audit,
                includeWebTools: true, onEvent: ev => events.Enqueue(ev), auditLabel: "CLI Agent");
            Assert.HasCount(4, adapter.ListTools());
            Assert.IsTrue(adapter.ListTools().Any(t => t.Name == "web_search"));
            Assert.IsTrue(adapter.ListTools().Any(t => t.Name == "web_fetch"));

            var search = await adapter.CallAsync("web_search", "{}", new McpToolContext("s", McpAccessLevel.Ask));
            Assert.IsTrue(search.Success);
            Assert.AreEqual("search:ok", search.Output);
            Assert.AreEqual(1, prompt.Calls);

            // A second web call in the same run reuses the first web approval.
            var fetch = await adapter.CallAsync("web_fetch", "{}", new McpToolContext("s", McpAccessLevel.Ask));
            Assert.IsTrue(fetch.Success);
            Assert.AreEqual("fetch:ok", fetch.Output);
            Assert.AreEqual(1, prompt.Calls);

            var read = await adapter.CallAsync("read", "{}", new McpToolContext("s", McpAccessLevel.Ask));
            Assert.IsTrue(read.Success);
            Assert.AreEqual(1, prompt.Calls);

            var write = await adapter.CallAsync("write", "{}", new McpToolContext("s", McpAccessLevel.Ask));
            Assert.IsTrue(write.Success);
            Assert.AreEqual(2, prompt.Calls);

            Assert.HasCount(4, adapter.ToolCalls);
            Assert.IsTrue(adapter.ToolCalls.All(record => record.Approved && record.Executed));
            Assert.IsTrue(events.Any(ev => ev.Kind == AiAgentEventKind.ToolCompleted && ev.ToolName == "web_search"));
            Assert.IsTrue(events.Any(ev => ev.Kind == AiAgentEventKind.ToolApproved && ev.ToolName == "web_fetch"));
            Assert.IsGreaterThanOrEqualTo(4, audit.ReadTail(10).Count);
        }
        finally
        {
            host.Dispose();
            services.Dispose();
            try { Directory.Delete(temp, true); } catch (IOException) { }
        }
    }

    [TestMethod]
    public async Task Runner_exposes_loopback_mcp_with_fresh_token_and_applies_approval_gate()
    {
        var temp = CreateTempDirectory("attoy-cli-bridge");
        using var store = ConfigStore.Open(Path.Combine(temp, "config.db"));
        var settings = new SettingsService(store);
        var services = new AppServices(store, settings, new HostCatalog(store), temp);
        var host = new AiToolHost(services);
        try
        {
            var catalog = new AiToolCatalog(
            [
                new FakeNamedTool("ping", AiRiskLevel.Low, "pong"),
                new FakeNamedTool("mutate", AiRiskLevel.Medium, "changed"),
                new FakeNamedTool("web_search", AiRiskLevel.Medium, "web:ok"),
            ]);
            var prompt = new ScriptedPrompt(call =>
                call == 1 ? AiApprovalResult.AllowOnce() : AiApprovalResult.Reject("测试拒绝"));
            var audit = new AiAuditLog(Path.Combine(temp, "audit.jsonl"));
            var events = new ConcurrentQueue<AiAgentEvent>();
            var provider = new AiProvider
            {
                Id = "cli-bridge",
                Name = "CLI bridge",
                Kind = AiProviderKind.LocalCli,
                CliAdapterId = "claude-code",
                CliPath = Path.Combine(temp, "claude"),
            };
            var workspace = Path.Combine(temp, "ai-cli");
            AiCliMcpBinding? seenBinding = null;
            AiProvider? seenProvider = null;
            IReadOnlyList<AiChatMessage>? seenMessages = null;
            var runner = new AiCliAgentRunner(
                catalog, host, new AiApprovalGate(prompt), workspace, audit,
                executor: async (executorProvider, messages, binding, root, cancellationToken) =>
                {
                    seenProvider = executorProvider;
                    seenMessages = messages;
                    seenBinding = binding;
                    Assert.AreEqual(workspace, root);
                    StringAssert.StartsWith(binding.Endpoint, "http://127.0.0.1:");
                    StringAssert.StartsWith(binding.ServerName, "attoy_");
                    Assert.AreEqual(64, binding.Token.Length);
                    CollectionAssert.Contains(binding.ToolNames.ToList(), "ping");
                    CollectionAssert.Contains(binding.ToolNames.ToList(), "mutate");
                    CollectionAssert.Contains(binding.ToolNames.ToList(), "web_search");

                    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
                    var initBody = """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}""";
                    var unauthorized = await PostMcpAsync(http, binding, initBody, null, authorize: false, cancellationToken);
                    Assert.AreEqual(HttpStatusCode.Unauthorized, unauthorized.Status);
                    Assert.IsFalse(unauthorized.Body.Contains(binding.Token, StringComparison.Ordinal));

                    var init = await PostMcpAsync(http, binding, initBody, null, authorize: true, cancellationToken);
                    Assert.AreEqual(HttpStatusCode.OK, init.Status);
                    Assert.IsFalse(string.IsNullOrWhiteSpace(init.SessionId));
                    var session = init.SessionId!;

                    var list = await PostMcpAsync(http, binding,
                        """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""", session, authorize: true, cancellationToken);
                    StringAssert.Contains(list.Body, "\"ping\"");
                    StringAssert.Contains(list.Body, "\"web_search\"");

                    var ping = await PostMcpAsync(http, binding,
                        """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"ping","arguments":{}}}""",
                        session, authorize: true, cancellationToken);
                    StringAssert.Contains(ping.Body, "pong");
                    StringAssert.Contains(ping.Body, "\"isError\":false");

                    var mutateAllowed = await PostMcpAsync(http, binding,
                        """{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"mutate","arguments":{}}}""",
                        session, authorize: true, cancellationToken);
                    StringAssert.Contains(mutateAllowed.Body, "changed");
                    StringAssert.Contains(mutateAllowed.Body, "\"isError\":false");

                    var mutateDenied = await PostMcpAsync(http, binding,
                        """{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"mutate","arguments":{}}}""",
                        session, authorize: true, cancellationToken);
                    using (var deniedDoc = JsonDocument.Parse(mutateDenied.Body))
                    {
                        var deniedResult = deniedDoc.RootElement.GetProperty("result");
                        Assert.IsTrue(deniedResult.GetProperty("isError").GetBoolean());
                        StringAssert.Contains(deniedResult.GetProperty("content")[0].GetProperty("text").GetString(), "测试拒绝");
                    }
                    return new AiChatResponse("final bridge answer", 11, 5);
                });

            var outcome = await runner.RunAsync(
                provider,
                [new AiChatMessage("system", "agent system"), new AiChatMessage("user", "do it")],
                ev => events.Enqueue(ev));
            Assert.AreEqual("final bridge answer", outcome.FinalText);
            Assert.HasCount(1, outcome.AddedMessages);
            Assert.HasCount(3, outcome.ToolCalls);
            Assert.AreEqual(2, prompt.Calls);
            Assert.AreEqual(provider.Id, seenProvider!.Id);
            Assert.AreEqual("system", seenMessages![0].Role);
            Assert.IsNotNull(seenBinding);
            Assert.IsTrue(outcome.ToolCalls.Any(record => record.Name == "ping" && record.Approved && record.Executed));
            Assert.IsTrue(outcome.ToolCalls.Any(record => record.Name == "mutate" && record.Approved && record.Executed));
            Assert.IsTrue(outcome.ToolCalls.Any(record => record.Name == "mutate" && !record.Approved && !record.Executed));
            Assert.IsTrue(events.Any(ev => ev.Kind == AiAgentEventKind.ToolDenied && ev.ToolName == "mutate"));
            Assert.IsTrue(events.Any(ev => ev.Kind == AiAgentEventKind.ToolCompleted && ev.ToolName == "ping"));
            Assert.IsGreaterThanOrEqualTo(3, audit.ReadTail(10).Count);
        }
        finally
        {
            host.Dispose();
            services.Dispose();
            try { Directory.Delete(temp, true); } catch (IOException) { }
        }
    }

    private static async Task<(HttpStatusCode Status, string Body, string? SessionId)> PostMcpAsync(
        HttpClient http, AiCliMcpBinding binding, string body, string? sessionId, bool authorize, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, binding.Endpoint)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        if (authorize) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", binding.Token);
        if (sessionId is not null) request.Headers.TryAddWithoutValidation("Mcp-Session-Id", sessionId);
        using var response = await http.SendAsync(request, cancellationToken);
        var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
        string? returnedSession = response.Headers.TryGetValues("Mcp-Session-Id", out var values) ? values.FirstOrDefault() : null;
        return (response.StatusCode, responseBody, returnedSession);
    }
}
