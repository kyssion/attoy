using System.Net;
using System.Text;
using System.Text.Json;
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
public sealed class S48AiReasoningAndCopyTests
{
    private sealed class CaptureHandler : HttpMessageHandler
    {
        private readonly string _responseJson;
        public CaptureHandler(string responseJson) => _responseJson = responseJson;
        public string? LastBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(_responseJson, Encoding.UTF8, "application/json"),
            };
        }
    }

    private sealed class FixedClient : IAiProviderClient
    {
        private readonly string? _reasoning;
        public FixedClient(string? reasoning = null) => _reasoning = reasoning;
        public Task<AiChatResponse> CompleteAsync(AiProvider provider, string? apiKey, IReadOnlyList<AiChatMessage> messages,
            IReadOnlyList<AiToolDefinition>? tools = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AiChatResponse("answer", 5, 2, null, _reasoning));
    }

    private static string NewTempDir(string prefix)
    {
        var dir = Path.Combine(Path.GetTempPath(), prefix + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [TestMethod]
    public void Provider_reasoning_effort_is_normalized_validated_and_roundtripped()
    {
        var dir = NewTempDir("attoy-s48-reasoning");
        try
        {
            using var store = ConfigStore.Open(Path.Combine(dir, "config.db"));
            var catalog = new AiProviderCatalog(store);
            var invalid = Assert.ThrowsExactly<AiProviderValidationException>(() => catalog.Add(new AiProvider
            {
                Name = "bad",
                Endpoint = "https://api.example.com/v1",
                Model = "m",
                ReasoningEffort = "turbo",
            }));
            StringAssert.Contains(string.Join("; ", invalid.Errors), "推理档位");

            var provider = catalog.Add(new AiProvider
            {
                Name = "OpenAI",
                Endpoint = "https://api.example.com/v1",
                Model = "m",
                ReasoningEffort = " HIGH ",
            });
            Assert.AreEqual("high", provider.ReasoningEffort);
            Assert.AreEqual("high", catalog.Get(provider.Id)!.ReasoningEffort);
            var decoded = AiProviderCatalog.Deserialize(AiProviderCatalog.Serialize(provider));
            Assert.AreEqual("high", decoded.ReasoningEffort);

            Assert.AreEqual("medium", AiReasoningLevels.Normalize("Medium"));
            Assert.IsNull(AiReasoningLevels.Normalize(" "));
            Assert.IsTrue(AiReasoningLevels.IsValid(" xhigh "));
            Assert.IsFalse(AiReasoningLevels.IsValid("turbo"));
            Assert.AreEqual(4096, AiReasoningLevels.AnthropicThinkingBudget("medium"));
            Assert.AreEqual(32768, AiReasoningLevels.AnthropicThinkingBudget("max"));
            Assert.AreEqual(0, AiReasoningLevels.AnthropicThinkingBudget("none"));
            Assert.AreEqual(0, AiReasoningLevels.AnthropicThinkingBudget(null));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    [TestMethod]
    public async Task OpenAi_compatible_client_sends_reasoning_effort_and_reads_reasoning_content()
    {
        var handler = new CaptureHandler(
            """{"choices":[{"message":{"role":"assistant","content":"answer","reasoning_content":"step one\nstep two"}}],"usage":{"prompt_tokens":4,"completion_tokens":2}}""");
        var client = new HttpAiProviderClient(new HttpClient(handler));
        var provider = new AiProvider
        {
            Id = "p1",
            Name = "o",
            Endpoint = "https://api.example.com/v1",
            Model = "reasoner",
            ReasoningEffort = "high",
        };
        var response = await client.CompleteAsync(provider, "sk", [new AiChatMessage("user", "hi")]);
        Assert.AreEqual("answer", response.Content);
        Assert.AreEqual("step one\nstep two", response.Reasoning);
        using (var doc = JsonDocument.Parse(handler.LastBody!))
        {
            Assert.AreEqual("high", doc.RootElement.GetProperty("reasoning_effort").GetString());
        }

        var plainProvider = provider with { ReasoningEffort = null };
        await client.CompleteAsync(plainProvider, "sk", [new AiChatMessage("user", "hi")]);
        using (var doc = JsonDocument.Parse(handler.LastBody!))
        {
            Assert.IsFalse(doc.RootElement.TryGetProperty("reasoning_effort", out _));
        }

        var objectHandler = new CaptureHandler(
            """{"choices":[{"message":{"content":"ok","reasoning":{"text":"object reasoning"}}}]}""");
        var objectResponse = await new HttpAiProviderClient(new HttpClient(objectHandler))
            .CompleteAsync(plainProvider, "sk", [new AiChatMessage("user", "hi")]);
        Assert.AreEqual("object reasoning", objectResponse.Reasoning);
    }

    [TestMethod]
    public async Task Anthropic_client_enables_thinking_budget_and_parses_thinking_blocks()
    {
        var handler = new CaptureHandler(
            """{"content":[{"type":"thinking","thinking":"plan A"},{"type":"thinking","thinking":"plan B"},{"type":"text","text":"final answer"}],"usage":{"input_tokens":3,"output_tokens":4}}""");
        var client = new HttpAiProviderClient(new HttpClient(handler));
        var provider = new AiProvider
        {
            Id = "p2",
            Name = "a",
            Kind = AiProviderKind.Anthropic,
            Endpoint = "https://api.anthropic.com",
            Model = "claude",
            MaxTokens = 1024,
            ReasoningEffort = "medium",
        };
        var response = await client.CompleteAsync(provider, "sk-ant", [new AiChatMessage("user", "hi")]);
        Assert.AreEqual("final answer", response.Content);
        Assert.AreEqual("plan A\n\nplan B", response.Reasoning);
        Assert.AreEqual(3, response.PromptTokens);
        Assert.AreEqual(4, response.CompletionTokens);
        using (var doc = JsonDocument.Parse(handler.LastBody!))
        {
            Assert.AreEqual(5120, doc.RootElement.GetProperty("max_tokens").GetInt32());
            var thinking = doc.RootElement.GetProperty("thinking");
            Assert.AreEqual("enabled", thinking.GetProperty("type").GetString());
            Assert.AreEqual(4096, thinking.GetProperty("budget_tokens").GetInt32());
        }

        var offProvider = provider with { ReasoningEffort = "none" };
        await client.CompleteAsync(offProvider, "sk-ant", [new AiChatMessage("user", "hi")]);
        using (var doc = JsonDocument.Parse(handler.LastBody!))
        {
            Assert.AreEqual(1024, doc.RootElement.GetProperty("max_tokens").GetInt32());
            Assert.IsFalse(doc.RootElement.TryGetProperty("thinking", out _));
        }
    }

    [TestMethod]
    public void Settings_page_edits_and_resets_provider_reasoning_effort()
    {
        var dir = NewTempDir("attoy-s48-settings");
        try
        {
            using var store = ConfigStore.Open(Path.Combine(dir, "config.db"));
            var vault = VaultStore.OpenOrCreate(Path.Combine(dir, "vault.json"), new MemoryKeyStore());
            var catalog = new AiProviderCatalog(store);
            var existing = catalog.Add(new AiProvider
            {
                Name = "old",
                Endpoint = "https://old.example/v1",
                Model = "m",
                ReasoningEffort = "low",
            });
            var vm = new SettingsPageViewModel(new SettingsService(store), _ => { }, vault, aiProviders: catalog);
            vm.Ai.SelectedAiProvider = vm.Ai.AiProviders.Single(p => p.Id == existing.Id);
            Assert.AreEqual("low", vm.Ai.SelectedAiReasoningEffort.Value);
            StringAssert.Contains(vm.Ai.AiProviders.Single().Summary, "推理 low");

            vm.Ai.SelectedAiReasoningEffort = vm.Ai.AiReasoningOptions.First(o => o.Value == "xhigh");
            vm.Ai.UpdateAiProviderCommand.Execute(null);
            Assert.AreEqual("xhigh", catalog.Get(existing.Id)!.ReasoningEffort);
            Assert.IsFalse(vm.Ai.HasAiProviderStatus && vm.Ai.AiProviderStatusMessage.Contains("失败"), vm.Ai.AiProviderStatusMessage);

            vm.Ai.NewAiProviderCommand.Execute(null);
            Assert.AreEqual(string.Empty, vm.Ai.SelectedAiReasoningEffort.Value);
            vm.Ai.AiProviderName = "new";
            vm.Ai.AiProviderEndpoint = "https://new.example/v1";
            vm.Ai.AiProviderModel = "m2";
            vm.Ai.SelectedAiReasoningEffort = vm.Ai.AiReasoningOptions.First(o => o.Value == "high");
            vm.Ai.AddAiProviderCommand.Execute(null);
            var added = catalog.List().Single(p => p.Name == "new");
            Assert.AreEqual("high", added.ReasoningEffort);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    [TestMethod]
    public async Task Agent_runner_returns_reasoning_from_the_final_response()
    {
        var dir = NewTempDir("attoy-s48-agent");
        try
        {
            using var store = ConfigStore.Open(Path.Combine(dir, "config.db"));
            var vault = VaultStore.OpenOrCreate(Path.Combine(dir, "vault.json"), new MemoryKeyStore());
            using var services = new AppServices(store, new SettingsService(store), new HostCatalog(store), dir, vault);
            using var host = new AiToolHost(services);
            var runner = new AiAgentRunner(new FixedClient("agent reasoning"), new AiToolCatalog([]), new AiApprovalGate(), host);
            var outcome = await runner.RunAsync(
                new AiProvider { Id = "p", Name = "o", Endpoint = "https://api.example.com/v1", Model = "m" },
                "sk",
                [new AiChatMessage("user", "q")]);
            Assert.AreEqual("answer", outcome.FinalText);
            Assert.AreEqual("agent reasoning", outcome.Reasoning);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    [TestMethod]
    public async Task Assistant_displays_persists_and_branches_reasoning_and_exposes_copy_text()
    {
        var dir = NewTempDir("attoy-s48-assistant");
        try
        {
            using var store = ConfigStore.Open(Path.Combine(dir, "config.db"));
            var vault = VaultStore.OpenOrCreate(Path.Combine(dir, "vault.json"), new MemoryKeyStore());
            var catalog = new AiProviderCatalog(store);
            var provider = catalog.Add(new AiProvider { Name = "test", Endpoint = "https://x.test/v1", Model = "m" });
            vault.SetSecret(provider.ApiKeyVaultName, "sk");
            var conversations = new AiConversationStore(Path.Combine(dir, "ai-conversations.json"));
            var vm = new AiAssistantViewModel(catalog, vault, new FixedClient("hidden reasoning"), conversations: conversations);
            vm.InputText = "first question";
            await vm.SendCommand.ExecuteAsync(null);
            Assert.HasCount(2, vm.Messages);
            var answer = vm.Messages[1];
            Assert.AreEqual("hidden reasoning", answer.Reasoning);
            Assert.IsTrue(answer.HasReasoning);
            Assert.AreEqual("answer", answer.CopyText);
            Assert.AreEqual("first question", vm.Messages[0].CopyText);
            Assert.IsFalse(vm.Messages[0].HasReasoning);

            var saved = conversations.Load().Single();
            Assert.AreEqual("hidden reasoning", saved.Display[1].Reasoning);

            var reloaded = new AiAssistantViewModel(catalog, vault, new FixedClient(), conversations: conversations);
            Assert.AreEqual("hidden reasoning", reloaded.Messages[1].Reasoning);

            Assert.IsTrue(vm.ContinueFromMessage(answer));
            Assert.AreEqual("hidden reasoning", vm.Messages[1].Reasoning);
            Assert.AreEqual("answer", vm.Messages[1].CopyText);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}
