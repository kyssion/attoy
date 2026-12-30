using System.Net;
using System.Net.Http;
using System.Text;
using Attoy.Ai;
using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.Core.Hosts;
using Attoy.Core.Records;
using Attoy.Core.Settings;
using Attoy.Infrastructure.Storage;
using Attoy.Security;

namespace Attoy.Tests.Ai;

[TestClass]
public sealed class AiContextSanitizerTests
{
    [TestMethod]
    public void Sanitizer_redacts_private_keys_url_credentials_tokens_and_assignments()
    {
        var text =
            "normal hello\n" +
            "-----BEGIN OPENSSH PRIVATE KEY-----\nSECRETKEYBODY\n-----END OPENSSH PRIVATE KEY-----\n" +
            "https://alice:urlpass@example.com/path\n" +
            "Authorization: Bearer bearer-secret-123\n" +
            "password=plainpass\n" +
            "api_key: \"sk-1234567890abcdef\"\n" +
            "ghp_123456789012345678901234567890\n" +
            "AKIAABCDEFGHIJKLMNOP\n" +
            "eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.signature123456\n" +
            "tail line";
        var sanitized = AiContextSanitizer.Sanitize(text);
        StringAssert.Contains(sanitized, "normal hello");
        StringAssert.Contains(sanitized, "tail line");
        StringAssert.Contains(sanitized, "[已脱敏私钥]");
        StringAssert.Contains(sanitized, "https://***@example.com/path");
        StringAssert.Contains(sanitized, "Bearer ***");
        StringAssert.Contains(sanitized, "password=***");
        Assert.DoesNotContain("SECRETKEYBODY", sanitized);
        Assert.DoesNotContain("urlpass", sanitized);
        Assert.DoesNotContain("bearer-secret-123", sanitized);
        Assert.DoesNotContain("plainpass", sanitized);
        Assert.DoesNotContain("sk-1234567890abcdef", sanitized);
        Assert.DoesNotContain("ghp_123456789012345678901234567890", sanitized);
        Assert.DoesNotContain("AKIAABCDEFGHIJKLMNOP", sanitized);
        Assert.DoesNotContain("signature123456", sanitized);
        Assert.AreEqual("", AiContextSanitizer.Sanitize(null));
        Assert.AreEqual("", AiContextSanitizer.BuildTerminalContext(null));
    }

    [TestMethod]
    public void BuildTerminalContext_truncates_to_budget_keeping_tail()
    {
        var context = new string('a', 200) + "TAIL";
        var built = AiContextSanitizer.BuildTerminalContext(context, 60);
        Assert.IsLessThanOrEqualTo(60, built.Length);
        StringAssert.Contains(built, "上下文已截断");
        StringAssert.EndsWith(built, "TAIL");
        Assert.AreEqual("short", AiContextSanitizer.BuildTerminalContext("short", 60));
    }
}

[TestClass]
public sealed class AiRequestLifecycleTests
{
    private sealed class TempEnv : IDisposable
    {
        public string Dir { get; }
        public AppServices Services { get; }
        public AiProviderCatalog Providers { get; }
        public AiProvider Provider { get; }
        public VaultStore Vault { get; }
        public TempEnv()
        {
            Dir = Path.Combine(Path.GetTempPath(), "attoy-ai-life-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Dir);
            var store = ConfigStore.Open(Path.Combine(Dir, "config.db"));
            Vault = VaultStore.OpenOrCreate(Path.Combine(Dir, "vault.json"), new MemoryKeyStore());
            Providers = new AiProviderCatalog(store);
            Provider = Providers.Add(new AiProvider { Name = "test", Endpoint = "https://x.test/v1", Model = "m" });
            Vault.SetSecret(Provider.ApiKeyVaultName, "sk-secret");
            Services = new AppServices(store, new SettingsService(store), new HostCatalog(store), Dir, Vault);
        }
        public void Dispose()
        {
            Services.Dispose();
            try { Directory.Delete(Dir, true); } catch (IOException) { }
        }
    }

    private sealed class HangingClient : IAiProviderClient
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<AiChatResponse> CompleteAsync(
            AiProvider provider,
            string? apiKey,
            IReadOnlyList<AiChatMessage> messages,
            IReadOnlyList<AiToolDefinition>? tools = null,
            CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return new AiChatResponse("never");
        }
    }

    private sealed class CapturingClient : IAiProviderClient
    {
        public List<IReadOnlyList<AiChatMessage>> Requests { get; } = [];
        public Task<AiChatResponse> CompleteAsync(
            AiProvider provider,
            string? apiKey,
            IReadOnlyList<AiChatMessage> messages,
            IReadOnlyList<AiToolDefinition>? tools = null,
            CancellationToken cancellationToken = default)
        {
            Requests.Add(messages);
            return Task.FromResult(new AiChatResponse("answer"));
        }
    }

    [TestMethod]
    public async Task Request_can_be_cancelled_and_times_out()
    {
        using var env = new TempEnv();
        var cancelClient = new HangingClient();
        var vm = new AiAssistantViewModel(env.Providers, env.Vault, cancelClient);
        vm.InputText = "slow";
        var run = vm.SendCommand.ExecuteAsync(null);
        await cancelClient.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.IsTrue(vm.IsBusy);
        Assert.IsTrue(vm.CanCancel);
        vm.CancelCommand.Execute(null);
        await run.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.AreEqual("请求已取消。", vm.StatusMessage);
        Assert.IsFalse(vm.IsBusy);
        Assert.IsFalse(vm.CanCancel);
        Assert.HasCount(1, vm.Messages);
        Assert.AreEqual("user", vm.Messages[0].Role);

        var timeoutClient = new HangingClient();
        var timeoutVm = new AiAssistantViewModel(env.Providers, env.Vault, timeoutClient, requestTimeout: TimeSpan.FromMilliseconds(60));
        timeoutVm.InputText = "too slow";
        await timeoutVm.SendCommand.ExecuteAsync(null);
        Assert.AreEqual("请求超时。", timeoutVm.StatusMessage);
        Assert.IsFalse(timeoutVm.IsBusy);
        Assert.HasCount(1, timeoutVm.Messages);
    }

    [TestMethod]
    public async Task Context_and_messages_are_sanitized_before_sending()
    {
        using var env = new TempEnv();
        var client = new CapturingClient();
        var context = "screen password=screenpass https://u:p@host/x";
        var vm = new AiAssistantViewModel(env.Providers, env.Vault, client, () => context);
        var ask = vm.BuildRequestMessages("api_key=userpass");
        var system = ask[0].Content;
        Assert.DoesNotContain("screenpass", system);
        Assert.DoesNotContain("u:p", system);
        StringAssert.Contains(system, "password=***");
        Assert.DoesNotContain("userpass", ask[^1].Content);
        var agent = vm.BuildAgentRequestMessages();
        Assert.DoesNotContain("screenpass", agent[0].Content);
        Assert.DoesNotContain("u:p", agent[0].Content);

        vm.InputText = "token=mytoken";
        await vm.SendCommand.ExecuteAsync(null);
        Assert.HasCount(1, client.Requests);
        Assert.DoesNotContain("mytoken", client.Requests[0][^1].Content);
    }

    [TestMethod]
    public void Agent_mode_approval_is_persisted_and_restored()
    {
        using var env = new TempEnv();
        var client = new CapturingClient();
        var settings = env.Services.Settings;
        var vm = new AiAssistantViewModel(env.Providers, env.Vault, client, settings: settings);
        Assert.AreEqual("ask", vm.SelectedMode!.Value);
        Assert.IsFalse(vm.IsAgentMode);
        Assert.IsFalse(settings.GetBool("ai_agent_mode_approved"));
        vm.SelectedMode = vm.ModeOptions.First(o => o.Value == "agent");
        Assert.IsTrue(vm.IsAgentSwitchConfirming);
        vm.ConfirmAgentModeCommand.Execute(null);
        Assert.IsTrue(vm.IsAgentMode);
        Assert.IsTrue(settings.GetBool("ai_agent_mode_approved"));

        var restored = new AiAssistantViewModel(env.Providers, env.Vault, client, settings: settings);
        Assert.AreEqual("agent", restored.SelectedMode!.Value);
        Assert.IsTrue(restored.IsAgentMode);
        Assert.IsFalse(restored.IsAgentSwitchConfirming);
        restored.CancelAgentModeCommand.Execute(null);
        Assert.AreEqual("ask", restored.SelectedMode!.Value);
        Assert.IsFalse(restored.IsAgentMode);
    }
}

[TestClass]
public sealed class AiProviderModelTests
{
    private sealed class CaptureHandler : HttpMessageHandler
    {
        private readonly string _responseBody;
        private readonly HttpStatusCode _status;
        public CaptureHandler(string responseBody, HttpStatusCode status = HttpStatusCode.OK)
        {
            _responseBody = responseBody;
            _status = status;
        }
        public HttpMethod? Method { get; private set; }
        public Uri? Uri { get; private set; }
        public string? Authorization { get; private set; }
        public Dictionary<string, string> Headers { get; } = new(StringComparer.OrdinalIgnoreCase);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Method = request.Method;
            Uri = request.RequestUri;
            Authorization = request.Headers.Authorization?.ToString();
            foreach (var header in request.Headers)
                Headers[header.Key] = string.Join(",", header.Value);
            return Task.FromResult(new HttpResponseMessage(_status)
            {
                Content = new StringContent(_responseBody, Encoding.UTF8, "application/json"),
            });
        }
    }

    [TestMethod]
    public async Task Provider_client_lists_models_for_openai_and_anthropic_and_handles_http_errors()
    {
        var handler = new CaptureHandler("""{"data":[{"id":"gpt-b"},{"id":"gpt-a"},{"id":"gpt-a"}]}""");
        var client = new HttpAiProviderClient(new HttpClient(handler));
        var openAi = new AiProvider { Id = "p1", Name = "o", Endpoint = "https://api.openai.com/v1", Model = "gpt-a" };
        var models = await client.ListModelsAsync(openAi, "sk-test");
        Assert.HasCount(2, models);
        Assert.AreEqual("gpt-a", models[0]);
        Assert.AreEqual("gpt-b", models[1]);
        Assert.AreEqual(HttpMethod.Get, handler.Method);
        Assert.AreEqual("https://api.openai.com/v1/models", handler.Uri!.ToString());
        Assert.AreEqual("Bearer sk-test", handler.Authorization);

        var suffixHandler = new CaptureHandler("""{"data":[{"id":"m1"}]}""");
        var suffixClient = new HttpAiProviderClient(new HttpClient(suffixHandler));
        var suffix = new AiProvider { Id = "p2", Name = "o", Endpoint = "https://api.example.com/v1/chat/completions", Model = "m1" };
        await suffixClient.ListModelsAsync(suffix, null);
        Assert.AreEqual("https://api.example.com/v1/models", suffixHandler.Uri!.ToString());

        var anthropicHandler = new CaptureHandler("""{"data":[{"id":"claude-b"},{"id":"claude-a"}]}""");
        var anthropicClient = new HttpAiProviderClient(new HttpClient(anthropicHandler));
        var anthropic = new AiProvider { Id = "p3", Name = "a", Kind = AiProviderKind.Anthropic, Endpoint = "https://api.anthropic.com", Model = "claude-a" };
        var anthropicModels = await anthropicClient.ListModelsAsync(anthropic, "sk-ant");
        Assert.HasCount(2, anthropicModels);
        Assert.AreEqual("claude-a", anthropicModels[0]);
        Assert.AreEqual(HttpMethod.Get, anthropicHandler.Method);
        Assert.AreEqual("https://api.anthropic.com/v1/models", anthropicHandler.Uri!.ToString());
        Assert.AreEqual("sk-ant", anthropicHandler.Headers["x-api-key"]);
        Assert.AreEqual("2023-06-01", anthropicHandler.Headers["anthropic-version"]);

        var unauthorized = new CaptureHandler("""{"error":{"message":"bad key"}}""", HttpStatusCode.Unauthorized);
        var errorClient = new HttpAiProviderClient(new HttpClient(unauthorized));
        var ex = await Assert.ThrowsExactlyAsync<AiProviderException>(() => errorClient.ListModelsAsync(openAi, "bad"));
        Assert.AreEqual(401, ex.StatusCode);
        StringAssert.Contains(ex.Message, "bad key");
        var malformed = new CaptureHandler("""{"data":[]}""");
        var empty = await Assert.ThrowsExactlyAsync<AiProviderException>(() =>
            new HttpAiProviderClient(new HttpClient(malformed)).ListModelsAsync(openAi, "sk"));
        StringAssert.Contains(empty.Message, "模型列表");
    }

    private sealed class ModelClient : IAiProviderClient
    {
        public int ListCalls { get; private set; }
        public AiProvider? LastProvider { get; private set; }
        public string? LastApiKey { get; private set; }
        public Task<AiChatResponse> CompleteAsync(
            AiProvider provider,
            string? apiKey,
            IReadOnlyList<AiChatMessage> messages,
            IReadOnlyList<AiToolDefinition>? tools = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new AiChatResponse("ok"));
        public Task<IReadOnlyList<string>> ListModelsAsync(AiProvider provider, string? apiKey, CancellationToken cancellationToken = default)
        {
            ListCalls++;
            LastProvider = provider;
            LastApiKey = apiKey;
            return Task.FromResult<IReadOnlyList<string>>(["gpt-b", "gpt-a"]);
        }
    }

    [TestMethod]
    public async Task Settings_page_updates_provider_and_refreshes_model_list()
    {
        var dir = Path.Combine(Path.GetTempPath(), "attoy-ai-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        using var store = ConfigStore.Open(Path.Combine(dir, "config.db"));
        var vault = VaultStore.OpenOrCreate(Path.Combine(dir, "vault.json"), new MemoryKeyStore());
        var catalog = new AiProviderCatalog(store);
        var provider = catalog.Add(new AiProvider { Name = "old", Endpoint = "https://old.example/v1", Model = "old-model" });
        vault.SetSecret(provider.ApiKeyVaultName, "sk-old");
        var client = new ModelClient();
        var vm = new SettingsPageViewModel(new SettingsService(store), _ => { }, vault, aiProviders: catalog, aiClient: client);
        vm.Ai.RefreshAiProviders();
        Assert.HasCount(1, vm.Ai.AiProviders);
        vm.Ai.SelectedAiProvider = vm.Ai.AiProviders[0];
        Assert.AreEqual("old", vm.Ai.AiProviderName);
        Assert.AreEqual("old-model", vm.Ai.AiProviderModel);

        vm.Ai.AiProviderName = "new-name";
        vm.Ai.SelectedAiProviderKind = vm.Ai.AiProviderKindOptions.First(o => o.Value == AiProviderKind.Anthropic);
        vm.Ai.AiProviderEndpoint = "https://new.example";
        vm.Ai.AiProviderModel = "claude-new";
        vm.Ai.AiProviderApiKey = "sk-new";
        vm.Ai.UpdateAiProviderCommand.Execute(null);
        Assert.IsFalse(vm.Ai.HasAiProviderStatus && vm.Ai.AiProviderStatusMessage.Contains("失败"), vm.Ai.AiProviderStatusMessage);
        StringAssert.Contains(vm.Ai.AiProviderStatusMessage, "已更新");
        var updated = catalog.Get(provider.Id)!;
        Assert.AreEqual("new-name", updated.Name);
        Assert.AreEqual(AiProviderKind.Anthropic, updated.Kind);
        Assert.AreEqual("https://new.example", updated.Endpoint);
        Assert.AreEqual("claude-new", updated.Model);
        Assert.AreEqual("sk-new", vault.GetSecret(provider.ApiKeyVaultName));
        Assert.HasCount(1, vm.Ai.AiProviders);

        vm.Ai.SelectedAiProvider = vm.Ai.AiProviders[0];
        vm.Ai.AiProviderModel = string.Empty;
        await vm.Ai.RefreshAiModelsCommand.ExecuteAsync(null);
        Assert.IsFalse(vm.Ai.HasAiProviderModelsStatus && vm.Ai.AiProviderModelsStatus.Contains("失败"), vm.Ai.AiProviderModelsStatus);
        StringAssert.Contains(vm.Ai.AiProviderModelsStatus, "已获取 2 个模型");
        Assert.HasCount(2, vm.Ai.AiModels);
        Assert.AreEqual("gpt-b", vm.Ai.AiModels[0]);
        Assert.AreEqual("gpt-b", vm.Ai.AiProviderModel);
        Assert.AreEqual("https://new.example", client.LastProvider!.Endpoint);
        Assert.AreEqual("sk-new", client.LastApiKey);
        Assert.AreEqual(1, client.ListCalls);

        vm.Ai.AiProviderEndpoint = "not-a-url";
        await vm.Ai.RefreshAiModelsCommand.ExecuteAsync(null);
        StringAssert.Contains(vm.Ai.AiProviderModelsStatus, "Endpoint");
        Assert.AreEqual(1, client.ListCalls);
        try { Directory.Delete(dir, true); } catch (IOException) { }
    }
}
