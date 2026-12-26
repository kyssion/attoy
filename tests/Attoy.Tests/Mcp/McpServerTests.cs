using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Attoy.Ai;
using Attoy.Mcp;

namespace Attoy.Tests.Mcp;

[TestClass]
public sealed class McpServerTests
{
    private sealed class FakeHandler : IMcpToolHandler
    {
        public List<McpAuditRecord>? Audits { get; set; }
        public IReadOnlyList<McpToolDescriptor> ListTools() =>
        [
            new("echo", "Echo text", "{\"type\":\"object\",\"properties\":{\"text\":{\"type\":\"string\"}}}", AiRiskLevel.Low),
            new("write_file", "Write something", "{\"type\":\"object\"}", AiRiskLevel.Medium),
        ];

        public Task<McpToolCallResult> CallAsync(string name, string argumentsJson, McpToolContext context, CancellationToken cancellationToken = default)
        {
            if (name == "echo")
            {
                using var doc = JsonDocument.Parse(argumentsJson);
                var text = doc.RootElement.TryGetProperty("text", out var value) ? value.GetString() : null;
                return Task.FromResult(new McpToolCallResult(true, "echo:" + text));
            }
            return Task.FromResult(new McpToolCallResult(false, "write not allowed in fake"));
        }
    }

    private sealed class AuditSink : IMcpAuditSink
    {
        public List<McpAuditRecord> Records { get; } = [];
        public void Record(McpAuditRecord record) => Records.Add(record);
    }

    [TestMethod]
    public async Task Protocol_handles_initialize_ping_tools_and_notifications()
    {
        var audit = new AuditSink();
        var session = new McpProtocolSession(new FakeHandler(), McpAccessLevel.Observe, audit, "sess");
        var init = await session.HandleJsonLineAsync("""
            {"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2024-11-05","capabilities":{},"clientInfo":{"name":"test","version":"1"}}}
            """);
        Assert.IsNotNull(init);
        using var initDoc = JsonDocument.Parse(init!);
        Assert.AreEqual("2024-11-05", initDoc.RootElement.GetProperty("result").GetProperty("protocolVersion").GetString());
        Assert.IsTrue(initDoc.RootElement.GetProperty("result").GetProperty("serverInfo").TryGetProperty("name", out _));

        Assert.IsNull(await session.HandleJsonLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}"""));
        Assert.IsNull(await session.HandleJsonLineAsync("""{"jsonrpc":"2.0","method":"unknown/notification"}"""));

        var ping = await session.HandleJsonLineAsync("""{"jsonrpc":"2.0","id":"p","method":"ping"}""");
        StringAssert.Contains(ping, "\"id\":\"p\"");

        var list = await session.HandleJsonLineAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");
        using var listDoc = JsonDocument.Parse(list!);
        var tools = listDoc.RootElement.GetProperty("result").GetProperty("tools");
        Assert.HasCount(1, tools.EnumerateArray());
        Assert.AreEqual("echo", tools[0].GetProperty("name").GetString());

        var call = await session.HandleJsonLineAsync("""
            {"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"echo","arguments":{"text":"hi"}}}
            """);
        using var callDoc = JsonDocument.Parse(call!);
        Assert.IsFalse(callDoc.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
        Assert.AreEqual("echo:hi", callDoc.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString());
        Assert.HasCount(1, audit.Records);
        Assert.AreEqual("echo", audit.Records[0].Tool);
        Assert.IsTrue(audit.Records[0].Success);

        var denied = await session.HandleJsonLineAsync("""
            {"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"write_file","arguments":{}}}
            """);
        using var deniedDoc = JsonDocument.Parse(denied!);
        Assert.AreEqual(-32602, deniedDoc.RootElement.GetProperty("error").GetProperty("code").GetInt32());
    }

    [TestMethod]
    public async Task Protocol_returns_jsonrpc_errors_for_parse_unknown_and_not_initialized()
    {
        var session = new McpProtocolSession(new FakeHandler(), McpAccessLevel.All);
        var parse = await session.HandleJsonLineAsync("{not json");
        StringAssert.Contains(parse, "-32700");
        var beforeInit = await session.HandleJsonLineAsync("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""");
        StringAssert.Contains(beforeInit, "-32002");
        await session.HandleJsonLineAsync("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{}}""");
        var unknown = await session.HandleJsonLineAsync("""{"jsonrpc":"2.0","id":2,"method":"does/not/exist"}""");
        StringAssert.Contains(unknown, "-32601");
        var unknownTool = await session.HandleJsonLineAsync("""
            {"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"missing","arguments":{}}}
            """);
        StringAssert.Contains(unknownTool, "-32602");
        var badArgs = await session.HandleJsonLineAsync("""
            {"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"echo","arguments":[1]}}
            """);
        StringAssert.Contains(badArgs, "-32602");
    }

    [TestMethod]
    public async Task Stdio_server_handles_line_protocol_and_silent_notifications()
    {
        var input = new StringReader("""
            {"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}
            {"jsonrpc":"2.0","method":"notifications/initialized"}
            {"jsonrpc":"2.0","id":2,"method":"tools/list"}
            """);
        var output = new StringWriter();
        var server = new McpStdioServer(new FakeHandler(), McpAccessLevel.All);
        await server.RunAsync(input, output);
        var lines = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).ToList();
        Assert.HasCount(2, lines);
        using var first = JsonDocument.Parse(lines[0]);
        Assert.AreEqual("1", first.RootElement.GetProperty("id").GetRawText());
        using var second = JsonDocument.Parse(lines[1]);
        Assert.AreEqual(2, second.RootElement.GetProperty("result").GetProperty("tools").GetArrayLength());
    }

    [TestMethod]
    public async Task Http_server_enforces_bearer_session_isolation_and_tool_policy()
    {
        var audit = new AuditSink();
        using var server = new McpHttpServer(new McpServerOptions
        {
            ListenHost = "127.0.0.1",
            Port = 0,
            BearerToken = "test-token-1234567890",
            AccessLevel = McpAccessLevel.Observe,
            AuditSink = audit,
        }, new FakeHandler());
        server.Start();
        using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{server.BoundPort}") };

        var unauthorized = await client.PostAsync("/mcp", new StringContent("{}", Encoding.UTF8, "application/json"));
        Assert.AreEqual(HttpStatusCode.Unauthorized, unauthorized.StatusCode);

        var initBody = """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}""";
        var initRequest = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = new StringContent(initBody, Encoding.UTF8, "application/json") };
        initRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "test-token-1234567890");
        var initResponse = await client.SendAsync(initRequest);
        Assert.AreEqual(HttpStatusCode.OK, initResponse.StatusCode);
        var sessionId = initResponse.Headers.GetValues("Mcp-Session-Id").Single();
        Assert.IsFalse(string.IsNullOrEmpty(sessionId));
        StringAssert.Contains(await initResponse.Content.ReadAsStringAsync(), "2025-06-18");

        var missingSession = await PostAsync(client, """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");
        Assert.AreEqual(HttpStatusCode.BadRequest, missingSession.StatusCode);
        var unknownSession = await PostAsync(client, """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""", "nope");
        Assert.AreEqual(HttpStatusCode.NotFound, unknownSession.StatusCode);

        var listResponse = await PostAsync(client, """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""", sessionId);
        Assert.AreEqual(HttpStatusCode.OK, listResponse.StatusCode);
        StringAssert.Contains(await listResponse.Content.ReadAsStringAsync(), "\"echo\"");

        var callResponse = await PostAsync(client,
            """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"echo","arguments":{"text":"http"}}}""", sessionId);
        Assert.AreEqual(HttpStatusCode.OK, callResponse.StatusCode);
        StringAssert.Contains(await callResponse.Content.ReadAsStringAsync(), "echo:http");
        Assert.HasCount(1, audit.Records);

        var deniedResponse = await PostAsync(client,
            """{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"write_file","arguments":{}}}""", sessionId);
        StringAssert.Contains(await deniedResponse.Content.ReadAsStringAsync(), "-32602");

        Assert.IsTrue(server.RevokeSession(sessionId));
        var revoked = await PostAsync(client, """{"jsonrpc":"2.0","id":5,"method":"tools/list"}""", sessionId);
        Assert.AreEqual(HttpStatusCode.NotFound, revoked.StatusCode);
        server.Stop();
    }

    [TestMethod]
    public void Http_options_require_loopback_opt_in_and_minimum_token_for_remote()
    {
        Assert.ThrowsExactly<InvalidOperationException>(() => new McpHttpServer(new McpServerOptions
        {
            ListenHost = "0.0.0.0",
            Port = 0,
            BearerToken = "short",
        }, new FakeHandler()));
        var loopback = new McpHttpServer(new McpServerOptions
        {
            ListenHost = "localhost",
            Port = 0,
            BearerToken = "x",
        }, new FakeHandler());
        loopback.Dispose();
        Assert.ThrowsExactly<InvalidOperationException>(() => new McpHttpServer(new McpServerOptions
        {
            ListenHost = "0.0.0.0",
            AllowRemote = true,
            Port = 0,
            BearerToken = "short",
        }, new FakeHandler()));
        var remote = new McpHttpServer(new McpServerOptions
        {
            ListenHost = "0.0.0.0",
            AllowRemote = true,
            Port = 0,
            BearerToken = "token-1234567890abcdef",
        }, new FakeHandler());
        remote.Dispose();
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string body, string? sessionId = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "test-token-1234567890");
        if (sessionId is not null) request.Headers.TryAddWithoutValidation("Mcp-Session-Id", sessionId);
        return await client.SendAsync(request);
    }
}

[TestClass]
public sealed class McpNamedTokenTests
{
    private sealed class NamedTokenHandler : IMcpToolHandler
    {
        public IReadOnlyList<McpToolDescriptor> ListTools() =>
        [
            new("echo", "Echo", "{\"type\":\"object\"}", AiRiskLevel.Low),
            new("write_file", "Write", "{\"type\":\"object\"}", AiRiskLevel.Medium),
        ];
        public Task<McpToolCallResult> CallAsync(string name, string argumentsJson, McpToolContext context, CancellationToken cancellationToken = default) =>
            Task.FromResult(new McpToolCallResult(true, "ok"));
    }

    [TestMethod]
    public void Token_store_hashes_plaintext_authenticates_and_revokes()
    {
        var dir = Path.Combine(Path.GetTempPath(), "attoy-mcp-tokens-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "mcp-tokens.json");
        var store = new McpTokenStore(path);
        var created = store.Create("remote-agent", McpAccessLevel.Ask);
        Assert.HasCount(1, store.List());
        Assert.IsGreaterThanOrEqualTo(16, created.Plaintext.Length);
        Assert.AreEqual("remote-agent", store.Authenticate(created.Plaintext)!.Name);
        Assert.IsNull(store.Authenticate("wrong-token-1234567890"));
        Assert.DoesNotContain(created.Plaintext, File.ReadAllText(path));
        Assert.ThrowsExactly<ArgumentException>(() => store.Create("", McpAccessLevel.Observe));
        Assert.ThrowsExactly<ArgumentException>(() => store.Create("x", McpAccessLevel.Observe, "short"));
        Assert.IsTrue(store.Revoke(created.Token.Id));
        Assert.IsEmpty(store.List());
        try { Directory.Delete(dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public async Task Http_server_accepts_named_token_with_its_own_access_level_and_revocation()
    {
        var dir = Path.Combine(Path.GetTempPath(), "attoy-mcp-named-http-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var tokens = new McpTokenStore(Path.Combine(dir, "mcp-tokens.json"));
        var created = tokens.Create("full-access", McpAccessLevel.All);
        using var server = new McpHttpServer(new McpServerOptions
        {
            ListenHost = "127.0.0.1",
            Port = 0,
            BearerToken = "primary-token-123456",
            AccessLevel = McpAccessLevel.Observe,
            NamedTokens = tokens,
        }, new NamedTokenHandler());
        server.Start();
        using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{server.BoundPort}") };
        var initBody = """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}""";
        var request = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = new StringContent(initBody, Encoding.UTF8, "application/json") };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", created.Plaintext);
        using var initResponse = await client.SendAsync(request);
        Assert.AreEqual(HttpStatusCode.OK, initResponse.StatusCode);
        var session = initResponse.Headers.GetValues("Mcp-Session-Id").Single();
        var list = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""", Encoding.UTF8, "application/json"),
        };
        list.Headers.Authorization = new AuthenticationHeaderValue("Bearer", created.Plaintext);
        list.Headers.TryAddWithoutValidation("Mcp-Session-Id", session);
        using var listResponse = await client.SendAsync(list);
        StringAssert.Contains(await listResponse.Content.ReadAsStringAsync(), "write_file");

        tokens.Revoke(created.Token.Id);
        var revoked = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent("""{"jsonrpc":"2.0","id":3,"method":"tools/list"}""", Encoding.UTF8, "application/json"),
        };
        revoked.Headers.Authorization = new AuthenticationHeaderValue("Bearer", created.Plaintext);
        revoked.Headers.TryAddWithoutValidation("Mcp-Session-Id", session);
        using var revokedResponse = await client.SendAsync(revoked);
        Assert.AreEqual(HttpStatusCode.Unauthorized, revokedResponse.StatusCode);
        server.Stop();
        try { Directory.Delete(dir, true); } catch (IOException) { }
    }
}

[TestClass]
public sealed class McpServerHostTests
{
    [TestMethod]
    public async Task Host_starts_stops_and_serves_builtin_tools()
    {
        var dir = Path.Combine(Path.GetTempPath(), "attoy-mcp-host-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        using var store = Attoy.Infrastructure.Storage.ConfigStore.Open(Path.Combine(dir, "config.db"));
        var services = new Attoy.App.Services.AppServices(store, new Attoy.Core.Settings.SettingsService(store), new Attoy.Core.Hosts.HostCatalog(store), dir);
        var host = new Attoy.App.Services.AiToolHost(services);
        try
        {
            using var runtime = new Attoy.App.Services.McpServerHost(services, () => host, () => new NoApprovalPrompt());
            string? status = null;
            runtime.StatusChanged += message => status = message;
            runtime.Apply(true, "127.0.0.1", 0, McpAccessLevel.Observe, false, "mcp-token-123456");
            Assert.IsTrue(runtime.IsRunning);
            Assert.IsNotNull(runtime.Endpoint);
            var endpoint = new Uri(runtime.Endpoint!);
            using var client = new HttpClient();
            var init = new HttpRequestMessage(HttpMethod.Post, new Uri(endpoint, "/mcp"))
            {
                Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}""", Encoding.UTF8, "application/json"),
            };
            init.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "mcp-token-123456");
            using var response = await client.SendAsync(init);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
            var session = response.Headers.GetValues("Mcp-Session-Id").Single();
            var list = new HttpRequestMessage(HttpMethod.Post, new Uri(endpoint, "/mcp"))
            {
                Content = new StringContent("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""", Encoding.UTF8, "application/json"),
            };
            list.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "mcp-token-123456");
            list.Headers.TryAddWithoutValidation("Mcp-Session-Id", session);
            using var listResponse = await client.SendAsync(list);
            var body = await listResponse.Content.ReadAsStringAsync();
            StringAssert.Contains(body, "host_query");
            Assert.DoesNotContain(body, "terminal_exec");
            runtime.Apply(false, "127.0.0.1", 0, McpAccessLevel.Observe, false, "mcp-token-123456");
            Assert.IsFalse(runtime.IsRunning);
            Assert.IsNotNull(status);
        }
        finally
        {
            services.Dispose();
            store.Dispose();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    private sealed class NoApprovalPrompt : Attoy.Ai.IAiApprovalPrompt
    {
        public Task<Attoy.Ai.AiApprovalResult> RequestAsync(Attoy.Ai.AiApprovalRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(Attoy.Ai.AiApprovalResult.Reject("test"));
    }
}

[TestClass]
public sealed class McpToolHandlerAdapterTests
{
    private sealed class FakeTool : Attoy.App.Services.AiTool
    {
        private readonly string _name;
        private readonly AiRiskLevel _risk;
        public FakeTool(string name, AiRiskLevel risk) { _name = name; _risk = risk; }
        public override string Name => _name;
        public override string Description => "fake " + _name;
        public override string ParametersJsonSchema => "{\"type\":\"object\"}";
        public override AiRiskLevel BaseRisk => _risk;
        public override Task<Attoy.App.Services.AiToolExecutionResult> ExecuteAsync(Attoy.App.Services.AiToolHost host, string argumentsJson, CancellationToken cancellationToken = default) =>
            Task.FromResult(new Attoy.App.Services.AiToolExecutionResult(true, "ran " + _name));
    }

    [TestMethod]
    public async Task Adapter_enforces_observe_ask_and_all_policy()
    {
        var dir = Path.Combine(Path.GetTempPath(), "attoy-mcp-adapter-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        using var store = Attoy.Infrastructure.Storage.ConfigStore.Open(Path.Combine(dir, "config.db"));
        var services = new Attoy.App.Services.AppServices(store, new Attoy.Core.Settings.SettingsService(store), new Attoy.Core.Hosts.HostCatalog(store), dir);
        var host = new Attoy.App.Services.AiToolHost(services);
        try
        {
            var catalog = new Attoy.App.Services.AiToolCatalog([new FakeTool("read", AiRiskLevel.Low), new FakeTool("write", AiRiskLevel.Medium)]);
            var audit = new Attoy.App.Services.AiAuditLog(Path.Combine(dir, "ai-audit.jsonl"));
            var adapter = new Attoy.App.Services.McpToolHandlerAdapter(catalog, host, new Attoy.Ai.AiApprovalGate(prompt: null), audit);
            Assert.HasCount(2, adapter.ListTools());

            var observed = await adapter.CallAsync("read", "{}", new McpToolContext("s", McpAccessLevel.Observe));
            Assert.IsTrue(observed.Success);
            Assert.AreEqual("ran read", observed.Output);
            var denied = await adapter.CallAsync("write", "{}", new McpToolContext("s", McpAccessLevel.Observe));
            Assert.IsFalse(denied.Success);
            StringAssert.Contains(denied.Output, "observe");

            var askDenied = await adapter.CallAsync("write", "{}", new McpToolContext("s", McpAccessLevel.Ask));
            Assert.IsFalse(askDenied.Success);
            StringAssert.Contains(askDenied.Output, "审批");

            var allowed = await adapter.CallAsync("write", "{}", new McpToolContext("s", McpAccessLevel.All));
            Assert.IsTrue(allowed.Success);
            Assert.AreEqual("ran write", allowed.Output);
            Assert.IsTrue(File.Exists(audit.FilePath));
            Assert.IsGreaterThanOrEqualTo(3, audit.ReadTail(10).Count);
        }
        finally
        {
            host.Dispose();
            services.Dispose();
            store.Dispose();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}
