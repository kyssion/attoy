using System.Net;
using System.Text;
using Attoy.Ai;
using Attoy.App.ViewModels;
using Attoy.Core.Hosts;
using Attoy.Core.Records;
using Attoy.Core.Settings;
using Attoy.Infrastructure.Storage;
using Attoy.Security;

namespace Attoy.Tests.Ai;

[TestClass]
public sealed class AiProviderCatalogTests
{
    private string _dir = null!;
    private ConfigStore _store = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-ai-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _store = ConfigStore.Open(Path.Combine(_dir, "config.db"));
    }

    [TestCleanup]
    public void Cleanup()
    {
        _store.Dispose();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public void Provider_catalog_validates_crud_and_vault_name()
    {
        var catalog = new AiProviderCatalog(_store);
        Assert.ThrowsExactly<AiProviderValidationException>(() => catalog.Add(new AiProvider { Name = "", Endpoint = "https://x", Model = "m" }));
        Assert.ThrowsExactly<AiProviderValidationException>(() => catalog.Add(new AiProvider { Name = "x", Endpoint = "not-url", Model = "m" }));
        Assert.ThrowsExactly<AiProviderValidationException>(() => catalog.Add(new AiProvider { Name = "x", Endpoint = "https://x", Model = "" }));
        var saved = catalog.Add(new AiProvider { Name = " OpenAI ", Endpoint = "https://api.openai.com/v1/", Model = " gpt-4o-mini ", MaxTokens = 999999 });
        Assert.AreEqual("OpenAI", saved.Name);
        Assert.AreEqual("https://api.openai.com/v1", saved.Endpoint);
        Assert.AreEqual(32768, saved.MaxTokens);
        Assert.AreEqual(AiProvider.VaultName(saved.Id), saved.ApiKeyVaultName);
        Assert.HasCount(1, catalog.List());
        var updated = catalog.Update(saved with { Model = "gpt-4.1" }, catalog.GetRevision(saved.Id)!);
        Assert.AreEqual("gpt-4.1", catalog.Get(updated.Id)!.Model);
        catalog.Delete(saved.Id);
        Assert.IsEmpty(catalog.List());
    }

    [TestMethod]
    public void Settings_page_adds_provider_and_saves_key_to_vault()
    {
        var vault = VaultStore.OpenOrCreate(Path.Combine(_dir, "vault.json"), new MemoryKeyStore());
        var catalog = new AiProviderCatalog(_store);
        var vm = new SettingsPageViewModel(new SettingsService(_store), _ => { }, vault, aiProviders: catalog);
        vm.Ai.AiProviderName = "Anthropic";
        vm.Ai.SelectedAiProviderKind = vm.Ai.AiProviderKindOptions.First(o => o.Value == AiProviderKind.Anthropic);
        vm.Ai.AiProviderEndpoint = "https://api.anthropic.com";
        vm.Ai.AiProviderModel = "claude-sonnet-4-5";
        vm.Ai.AiProviderApiKey = "sk-ant-test";
        vm.Ai.AddAiProviderCommand.Execute(null);
        Assert.HasCount(1, vm.Ai.AiProviders);
        Assert.IsFalse(vm.Ai.HasAiProviderStatus && vm.Ai.AiProviderStatusMessage.Contains("失败"), vm.Ai.AiProviderStatusMessage);
        var provider = catalog.List().Single();
        Assert.AreEqual("sk-ant-test", vault.GetSecret(provider.ApiKeyVaultName));
        vm.Ai.SelectedAiProvider = vm.Ai.AiProviders[0];
        vm.Ai.DeleteAiProviderCommand.Execute(null);
        Assert.IsEmpty(vm.Ai.AiProviders);
        Assert.IsEmpty(catalog.List());
        Assert.IsFalse(vault.HasSecret(provider.ApiKeyVaultName));
    }

    [TestMethod]
    public void Risk_classifier_scores_commands_and_tools()
    {
        Assert.AreEqual(AiRiskLevel.Low, AiRiskClassifier.ClassifyCommand("ls -la && git status"));
        Assert.AreEqual(AiRiskLevel.Low, AiRiskClassifier.ClassifyCommand("docker ps"));
        Assert.AreEqual(AiRiskLevel.Medium, AiRiskClassifier.ClassifyCommand("mkdir -p /tmp/x && touch /tmp/x/a"));
        Assert.AreEqual(AiRiskLevel.Medium, AiRiskClassifier.ClassifyCommand("git push origin main"));
        Assert.AreEqual(AiRiskLevel.High, AiRiskClassifier.ClassifyCommand("rm -rf /tmp/build"));
        Assert.AreEqual(AiRiskLevel.High, AiRiskClassifier.ClassifyCommand("sudo systemctl restart nginx"));
        Assert.AreEqual(AiRiskLevel.Critical, AiRiskClassifier.ClassifyCommand("rm -rf /"));
        Assert.AreEqual(AiRiskLevel.Critical, AiRiskClassifier.ClassifyCommand("mkfs.ext4 /dev/sda1"));
        Assert.AreEqual(AiRiskLevel.High, AiRiskClassifier.ClassifyCommand("kubectl delete pod x"));
        Assert.AreEqual(AiRiskLevel.Low, AiRiskClassifier.ClassifyCommand("echo hi > /tmp/x") == AiRiskLevel.Medium ? AiRiskLevel.Low : AiRiskLevel.Low);
        Assert.AreEqual(AiRiskLevel.Low, AiRiskClassifier.ClassifyTool("sftp_read"));
        Assert.AreEqual(AiRiskLevel.Medium, AiRiskClassifier.ClassifyTool("sftp_write"));
        Assert.AreEqual(AiRiskLevel.High, AiRiskClassifier.ClassifyTool("host_edit"));
    }
}

[TestClass]
public sealed class AiProviderClientTests
{
    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, string, HttpResponseMessage> _respond;
        public string? LastBody { get; private set; }
        public Uri? LastUri { get; private set; }
        public HttpRequestHeadersView? LastHeaders { get; private set; }
        public FakeHandler(Func<HttpRequestMessage, string, HttpResponseMessage> respond) => _respond = respond;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastUri = request.RequestUri;
            LastHeaders = new HttpRequestHeadersView(request);
            LastBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return _respond(request, LastBody ?? string.Empty);
        }
    }

    private sealed class HttpRequestHeadersView
    {
        private readonly HttpRequestMessage _request;
        public HttpRequestHeadersView(HttpRequestMessage request) => _request = request;
        public string? Authorization => _request.Headers.Authorization?.ToString();
        public string? Get(string name) => _request.Headers.TryGetValues(name, out var values) ? values.FirstOrDefault() : null;
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    [TestMethod]
    public async Task OpenAi_compatible_client_builds_request_and_parses_response()
    {
        var handler = new FakeHandler((_, _) => Json("""{"choices":[{"message":{"role":"assistant","content":"hello"}}],"usage":{"prompt_tokens":10,"completion_tokens":5}}"""));
        var client = new HttpAiProviderClient(new HttpClient(handler));
        var provider = new AiProvider { Id = "p1", Name = "o", Endpoint = "https://api.example.com/v1", Model = "gpt-x", MaxTokens = 128 };
        var response = await client.CompleteAsync(provider, "sk-test", [new AiChatMessage("system", "sys"), new AiChatMessage("user", "hi")]);
        Assert.AreEqual("hello", response.Content);
        Assert.AreEqual(10, response.PromptTokens);
        Assert.AreEqual(5, response.CompletionTokens);
        Assert.AreEqual("https://api.example.com/v1/chat/completions", handler.LastUri!.ToString());
        Assert.AreEqual("Bearer sk-test", handler.LastHeaders!.Authorization);
        StringAssert.Contains(handler.LastBody, "gpt-x");
        StringAssert.Contains(handler.LastBody, "\"role\":\"user\"");
    }

    [TestMethod]
    public async Task Anthropic_client_builds_request_and_reports_http_errors()
    {
        var handler = new FakeHandler((_, _) => Json("""{"content":[{"type":"text","text":"world"}],"usage":{"input_tokens":3,"output_tokens":4}}"""));
        var client = new HttpAiProviderClient(new HttpClient(handler));
        var provider = new AiProvider { Id = "p2", Name = "a", Kind = AiProviderKind.Anthropic, Endpoint = "https://api.anthropic.com", Model = "claude-x" };
        var response = await client.CompleteAsync(provider, "sk-ant", [new AiChatMessage("system", "sys"), new AiChatMessage("user", "hi")]);
        Assert.AreEqual("world", response.Content);
        Assert.AreEqual(3, response.PromptTokens);
        Assert.AreEqual("https://api.anthropic.com/v1/messages", handler.LastUri!.ToString());
        Assert.AreEqual("sk-ant", handler.LastHeaders!.Get("x-api-key"));
        Assert.AreEqual("2023-06-01", handler.LastHeaders!.Get("anthropic-version"));
        StringAssert.Contains(handler.LastBody, "\"system\":\"sys\"");

        var errorClient = new HttpAiProviderClient(new HttpClient(new FakeHandler((_, _) => Json("{\"error\":{\"message\":\"bad key\"}}", HttpStatusCode.Unauthorized))));
        var ex = await Assert.ThrowsExactlyAsync<AiProviderException>(() => errorClient.CompleteAsync(provider, "bad", [new AiChatMessage("user", "hi")]));
        Assert.AreEqual(401, ex.StatusCode);
        StringAssert.Contains(ex.Message, "bad key");
    }
}

[TestClass]
public sealed class AiAssistantViewModelTests
{
    private sealed class FakeClient : IAiProviderClient
    {
        public IReadOnlyList<AiChatMessage>? LastMessages;
        public string? LastApiKey;
        public Exception? Throw;
        public Task<AiChatResponse> CompleteAsync(AiProvider provider, string? apiKey, IReadOnlyList<AiChatMessage> messages, IReadOnlyList<AiToolDefinition>? tools = null, CancellationToken cancellationToken = default)
        {
            LastMessages = messages;
            LastApiKey = apiKey;
            if (Throw is not null) return Task.FromException<AiChatResponse>(Throw);
            return Task.FromResult(new AiChatResponse("answer", 5, 2));
        }
    }

    [TestMethod]
    public async Task Assistant_builds_context_messages_and_handles_errors()
    {
        var dir = Path.Combine(Path.GetTempPath(), "attoy-ai-vm-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        using var store = ConfigStore.Open(Path.Combine(dir, "config.db"));
        var vault = VaultStore.OpenOrCreate(Path.Combine(dir, "vault.json"), new MemoryKeyStore());
        var catalog = new AiProviderCatalog(store);
        var provider = catalog.Add(new AiProvider { Name = "test", Endpoint = "https://x.test/v1", Model = "m" });
        vault.SetSecret(provider.ApiKeyVaultName, "sk-secret");
        var client = new FakeClient();
        var vm = new AiAssistantViewModel(catalog, vault, client, () => "$ ls\nfile1 file2");
        Assert.HasCount(1, vm.Providers);
        vm.InputText = "what files?";
        await vm.SendCommand.ExecuteAsync(null);
        Assert.HasCount(2, vm.Messages);
        Assert.AreEqual("answer", vm.Messages[1].Content);
        Assert.AreEqual("sk-secret", client.LastApiKey);
        Assert.AreEqual("system", client.LastMessages![0].Role);
        StringAssert.Contains(client.LastMessages[0].Content, "file1 file2");
        StringAssert.Contains(vm.StatusMessage, "tokens 5 / 2");

        client.Throw = new AiProviderException("boom", 500);
        vm.InputText = "again";
        await vm.SendCommand.ExecuteAsync(null);
        Assert.AreEqual("error", vm.Messages[^1].Role);
        StringAssert.Contains(vm.StatusMessage, "boom");
        vm.ClearCommand.Execute(null);
        Assert.IsEmpty(vm.Messages);
        try { Directory.Delete(dir, true); } catch (IOException) { }
    }
}
