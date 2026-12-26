using System.Net;
using System.Text;
using Attoy.Ai;
using Attoy.App.Services;
using Attoy.Core.Hosts;
using Attoy.Core.Records;
using Attoy.Core.Settings;
using Attoy.Infrastructure.Storage;
using Attoy.Mcp;
using Attoy.Security;

namespace Attoy.Tests.Ai;

[TestClass]
public sealed class AiWebTests
{
    private sealed class StubHandler : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];
        public Queue<HttpResponseMessage> Responses { get; } = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(Responses.Count > 0 ? Responses.Dequeue() : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private static HttpResponseMessage Html(string html) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(html, Encoding.UTF8, "text/html"),
    };

    [TestMethod]
    public async Task Search_parses_bing_rss_and_fetch_sanitizes_html()
    {
        var handler = new StubHandler();
        var rss = """
            <?xml version="1.0" encoding="utf-8"?>
            <rss version="2.0"><channel>
              <item><title>Attoy Docs</title><link>https://example.com/docs</link><description>&lt;b&gt;SSH&lt;/b&gt; workspace</description></item>
              <item><title>Second</title><link>https://example.com/2</link><description>Two</description></item>
            </channel></rss>
            """;
        handler.Responses.Enqueue(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(rss, Encoding.UTF8, "application/rss+xml") });
        using var web = new AiWebService(handler);
        var result = await web.SearchAsync("attoy ssh", 2);
        StringAssert.Contains(result, "1. Attoy Docs");
        StringAssert.Contains(result, "https://example.com/docs");
        StringAssert.Contains(result, "SSH workspace");
        Assert.DoesNotContain("<b>", result);
        StringAssert.Contains(handler.Requests[0].RequestUri!.Query, "format=rss");
        StringAssert.Contains(handler.Requests[0].RequestUri!.Query, "q=attoy%20ssh");

        handler.Responses.Enqueue(Html("<html><head><script>alert(1)</script><style>x{}</style></head><body><h1>Hello</h1><p>World &amp; friends</p></body></html>"));
        var page = await web.FetchAsync("https://example.com/page");
        StringAssert.Contains(page, "URL: https://example.com/page");
        StringAssert.Contains(page, "Hello");
        StringAssert.Contains(page, "World & friends");
        Assert.DoesNotContain("alert(1)", page);
        Assert.DoesNotContain("<h1>", page);
    }

    [TestMethod]
    public async Task Fetch_rejects_unsafe_urls_and_private_redirects()
    {
        Assert.ThrowsExactly<AiWebException>(() => AiWebService.ValidatePublicHttpsUrl("http://example.com"));
        Assert.ThrowsExactly<AiWebException>(() => AiWebService.ValidatePublicHttpsUrl("https://user:pass@example.com"));
        Assert.ThrowsExactly<AiWebException>(() => AiWebService.ValidatePublicHttpsUrl("https://example.com/#frag"));
        Assert.ThrowsExactly<AiWebException>(() => AiWebService.ValidatePublicHttpsUrl("https://localhost/"));
        Assert.ThrowsExactly<AiWebException>(() => AiWebService.ValidatePublicHttpsUrl("https://127.0.0.1/"));
        Assert.ThrowsExactly<AiWebException>(() => AiWebService.ValidatePublicHttpsUrl("https://10.0.0.5/"));
        Assert.ThrowsExactly<AiWebException>(() => AiWebService.ValidatePublicHttpsUrl("https://[::1]/"));

        var handler = new StubHandler();
        using var web = new AiWebService(handler);
        handler.Responses.Enqueue(new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new Uri("https://192.168.1.1/secret") } });
        await Assert.ThrowsExactlyAsync<AiWebException>(() => web.FetchAsync("https://example.com/start"));

        handler.Responses.Enqueue(new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new Uri("https://example.org/final") } });
        handler.Responses.Enqueue(Html("<p>redirected ok</p>"));
        var redirected = await web.FetchAsync("https://example.com/start");
        StringAssert.Contains(redirected, "https://example.org/final");
        StringAssert.Contains(redirected, "redirected ok");
    }

    [TestMethod]
    public async Task Tools_validate_arguments_and_adapter_hides_web_tools_from_mcp()
    {
        var dir = Path.Combine(Path.GetTempPath(), "attoy-web-tool-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        using var store = ConfigStore.Open(Path.Combine(dir, "config.db"));
        var services = new AppServices(store, new SettingsService(store), new HostCatalog(store), dir);
        var handler = new StubHandler();
        handler.Responses.Enqueue(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<rss><channel><item><title>T</title><link>https://e.test</link></item></channel></rss>", Encoding.UTF8, "application/xml") });
        using var web = new AiWebService(handler);
        var host = new AiToolHost(services, webService: web);
        try
        {
            var searchTool = new WebSearchTool();
            Assert.IsFalse((await searchTool.ExecuteAsync(host, "{}")).Success);
            Assert.IsFalse((await searchTool.ExecuteAsync(host, """{"query":"x","limit":11}""")).Success);
            var ok = await searchTool.ExecuteAsync(host, """{"query":"x","limit":1}""");
            Assert.IsTrue(ok.Success);
            var fetchTool = new WebFetchTool();
            Assert.IsFalse((await fetchTool.ExecuteAsync(host, """{"url":"http://example.com"}""")).Success);
            Assert.IsFalse((await fetchTool.ExecuteAsync(host, """{"url":"https://10.0.0.1/"}""")).Success);

            var catalog = new AiToolCatalog([new WebSearchTool(), new HostQueryTool()]);
            var adapter = new McpToolHandlerAdapter(catalog, host, new AiApprovalGate(prompt: null));
            Assert.HasCount(1, adapter.ListTools());
            Assert.AreEqual("host_query", adapter.ListTools()[0].Name);
            var denied = await adapter.CallAsync("web_search", """{"query":"x"}""", new McpToolContext("s", McpAccessLevel.All));
            Assert.IsFalse(denied.Success);
            StringAssert.Contains(denied.Output, "外部 MCP");
        }
        finally
        {
            host.Dispose();
            services.Dispose();
            store.Dispose();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    [TestMethod]
    public async Task Agent_approves_first_web_call_once_per_request()
    {
        var dir = Path.Combine(Path.GetTempPath(), "attoy-web-approval-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        using var store = ConfigStore.Open(Path.Combine(dir, "config.db"));
        var services = new AppServices(store, new SettingsService(store), new HostCatalog(store), dir);
        var provider = new AiProviderCatalog(store).Add(new AiProvider { Name = "test", Endpoint = "https://x.test/v1", Model = "m" });
        var handler = new StubHandler();
        for (var i = 0; i < 2; i++)
            handler.Responses.Enqueue(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<rss><channel><item><title>T</title><link>https://e.test</link></item></channel></rss>", Encoding.UTF8, "application/xml") });
        using var web = new AiWebService(handler);
        var host = new AiToolHost(services, webService: web);
        var prompt = new CountingPrompt();
        var client = new ScriptedClient(
            new AiChatResponse("", ToolCalls: [new AiToolCall("1", "web_search", """{"query":"one"}"""), new AiToolCall("2", "web_search", """{"query":"two"}""")]),
            new AiChatResponse("done"));
        try
        {
            var runner = new AiAgentRunner(client, new AiToolCatalog([new WebSearchTool()]), new AiApprovalGate(prompt), host);
            var outcome = await runner.RunAsync(provider, null, [new AiChatMessage("user", "search")]);
            Assert.AreEqual(1, prompt.Calls);
            Assert.HasCount(2, outcome.ToolCalls);
            Assert.AreEqual("done", outcome.FinalText);
        }
        finally
        {
            host.Dispose();
            services.Dispose();
            store.Dispose();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    private sealed class CountingPrompt : IAiApprovalPrompt
    {
        public int Calls { get; private set; }
        public Task<AiApprovalResult> RequestAsync(AiApprovalRequest request, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(AiApprovalResult.AllowOnce());
        }
    }

    private sealed class ScriptedClient : IAiProviderClient
    {
        private readonly Queue<AiChatResponse> _responses;
        public ScriptedClient(params AiChatResponse[] responses) => _responses = new Queue<AiChatResponse>(responses);
        public Task<AiChatResponse> CompleteAsync(AiProvider provider, string? apiKey, IReadOnlyList<AiChatMessage> messages,
            IReadOnlyList<AiToolDefinition>? tools = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(_responses.Dequeue());
    }
}
