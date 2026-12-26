using System.Net;
using System.Text;
using System.Text.Json;
using Attoy.Ai;
using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.Core.Hosts;
using Attoy.Core.Settings;
using Attoy.Infrastructure.Storage;
using Attoy.Security;

namespace Attoy.Tests.Ai;

[TestClass]
public sealed class AiAttachmentAndMentionTests
{
    private sealed class CaptureHandler : HttpMessageHandler
    {
        public Func<HttpRequestMessage, string, HttpResponseMessage>? Responder { get; set; }
        public string? LastBody { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return Responder is null ? new HttpResponseMessage(HttpStatusCode.OK) : Responder(request, LastBody ?? string.Empty);
        }
    }

    private sealed class CaptureClient : IAiProviderClient
    {
        public int Calls { get; private set; }
        public IReadOnlyList<AiChatMessage>? LastMessages { get; private set; }
        public Task<AiChatResponse> CompleteAsync(AiProvider provider, string? apiKey, IReadOnlyList<AiChatMessage> messages,
            IReadOnlyList<AiToolDefinition>? tools = null, CancellationToken cancellationToken = default)
        {
            Calls++;
            LastMessages = messages;
            return Task.FromResult(new AiChatResponse("answer", 3, 2));
        }
    }

    private static string CreateTempDirectory(string prefix)
    {
        var dir = Path.Combine(Path.GetTempPath(), prefix + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [TestMethod]
    public void Attachment_loader_accepts_bounded_text_and_images_and_rejects_invalid_files()
    {
        var temp = CreateTempDirectory("attoy-ai-attach");
        try
        {
            var textPath = Path.Combine(temp, "notes.txt");
            File.WriteAllText(textPath, "hello attachment");
            var text = AiAttachmentLoader.Load(textPath);
            Assert.IsFalse(text.IsImage);
            Assert.AreEqual("text/plain", text.MediaType);
            Assert.AreEqual("hello attachment", text.Text);
            Assert.AreEqual(16, text.SizeBytes);

            var longPath = Path.Combine(temp, "long.txt");
            File.WriteAllText(longPath, new string('x', AiAttachmentLimits.MaxTextChars + 250));
            var longAttachment = AiAttachmentLoader.Load(longPath);
            Assert.IsNotNull(longAttachment.Text);
            Assert.IsLessThanOrEqualTo(AiAttachmentLimits.MaxTextChars + 30, longAttachment.Text!.Length);
            StringAssert.Contains(longAttachment.Text, "已截断");

            var pngBytes = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3 };
            var pngPath = Path.Combine(temp, "shot.png");
            File.WriteAllBytes(pngPath, pngBytes);
            var image = AiAttachmentLoader.Load(pngPath);
            Assert.IsTrue(image.IsImage);
            Assert.AreEqual("image/png", image.MediaType);
            Assert.IsNull(image.Text);
            CollectionAssert.AreEqual(pngBytes, Convert.FromBase64String(image.Base64Data!));

            var badPngPath = Path.Combine(temp, "fake.png");
            File.WriteAllText(badPngPath, "not a png");
            Assert.ThrowsExactly<AiAttachmentException>(() => AiAttachmentLoader.Load(badPngPath));

            var binaryPath = Path.Combine(temp, "data.bin");
            File.WriteAllBytes(binaryPath, [0, 1, 2, 3]);
            Assert.ThrowsExactly<AiAttachmentException>(() => AiAttachmentLoader.Load(binaryPath));

            var invalidUtf8Path = Path.Combine(temp, "invalid.txt");
            File.WriteAllBytes(invalidUtf8Path, [0xFF, 0xFE, 0xFD]);
            Assert.ThrowsExactly<AiAttachmentException>(() => AiAttachmentLoader.Load(invalidUtf8Path));

            var largeTextPath = Path.Combine(temp, "huge.txt");
            File.WriteAllBytes(largeTextPath, new byte[AiAttachmentLimits.MaxTextFileBytes + 1]);
            Assert.ThrowsExactly<AiAttachmentException>(() => AiAttachmentLoader.Load(largeTextPath));
            Assert.ThrowsExactly<AiAttachmentException>(() => AiAttachmentLoader.Load(Path.Combine(temp, "missing.txt")));
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch (IOException) { }
        }
    }

    [TestMethod]
    public async Task Providers_encode_attachments_and_cli_rejects_images_and_flattens_text()
    {
        var pngBytes = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 9, 8, 7 };
        var imageBase64 = Convert.ToBase64String(pngBytes);
        var attachments = new List<AiAttachment>
        {
            new("notes.txt", "text/plain", false, 5, "important text", null),
            new("shot.png", "image/png", true, pngBytes.Length, null, imageBase64),
        };
        var message = new AiChatMessage("user", "what is this?", Attachments: attachments);

        var openAiHandler = new CaptureHandler
        {
            Responder = (_, _) => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"choices":[{"message":{"content":"ok"}}]}""", Encoding.UTF8, "application/json"),
            },
        };
        var openAiClient = new HttpAiProviderClient(new HttpClient(openAiHandler));
        var openAiProvider = new AiProvider { Id = "p1", Name = "o", Endpoint = "https://api.example.com/v1", Model = "m" };
        await openAiClient.CompleteAsync(openAiProvider, "key", [message]);
        using (var doc = JsonDocument.Parse(openAiHandler.LastBody!))
        {
            var content = doc.RootElement.GetProperty("messages")[0].GetProperty("content");
            Assert.AreEqual(JsonValueKind.Array, content.ValueKind);
            Assert.IsTrue(content.EnumerateArray().Any(part =>
                part.GetProperty("type").GetString() == "text" &&
                part.GetProperty("text").GetString()!.Contains("important text")));
            Assert.IsTrue(content.EnumerateArray().Any(part =>
                part.GetProperty("type").GetString() == "image_url" &&
                part.GetProperty("image_url").GetProperty("url").GetString() == "data:image/png;base64," + imageBase64));
        }

        var anthropicHandler = new CaptureHandler
        {
            Responder = (_, _) => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"content":[{"type":"text","text":"ok"}]}""", Encoding.UTF8, "application/json"),
            },
        };
        var anthropicClient = new HttpAiProviderClient(new HttpClient(anthropicHandler));
        var anthropicProvider = new AiProvider
        {
            Id = "p2", Name = "a", Kind = AiProviderKind.Anthropic, Endpoint = "https://api.anthropic.com", Model = "claude-x",
        };
        await anthropicClient.CompleteAsync(anthropicProvider, "key", [message]);
        using (var doc = JsonDocument.Parse(anthropicHandler.LastBody!))
        {
            var blocks = doc.RootElement.GetProperty("messages")[0].GetProperty("content");
            Assert.AreEqual(JsonValueKind.Array, blocks.ValueKind);
            Assert.IsTrue(blocks.EnumerateArray().Any(block =>
                block.GetProperty("type").GetString() == "text" &&
                block.GetProperty("text").GetString()!.Contains("附件「notes.txt」") &&
                block.GetProperty("text").GetString()!.Contains("important text")));
            Assert.IsTrue(blocks.EnumerateArray().Any(block =>
                block.GetProperty("type").GetString() == "image" &&
                block.GetProperty("source").GetProperty("type").GetString() == "base64" &&
                block.GetProperty("source").GetProperty("media_type").GetString() == "image/png" &&
                block.GetProperty("source").GetProperty("data").GetString() == imageBase64));
        }

        var prompt = AiCliRunner.BuildPrompt([message]);
        StringAssert.Contains(prompt, "important text");
        Assert.IsFalse(prompt.Contains(imageBase64, StringComparison.Ordinal));
        var cliProvider = new AiProvider
        {
            Id = "cli", Name = "cli", Kind = AiProviderKind.LocalCli, CliAdapterId = "claude-code", CliPath = "missing",
        };
        var cliFailure = await Assert.ThrowsExactlyAsync<AiCliException>(() =>
            AiCliRunner.CompleteAsync(cliProvider, [message], null, Path.Combine(Path.GetTempPath(), "attoy-ai-cli-attach")));
        Assert.AreEqual(AiCliFailureKind.Unsupported, cliFailure.Kind);
        StringAssert.Contains(cliFailure.Message, "图片附件");
    }

    [TestMethod]
    public async Task Assistant_attaches_files_persists_history_and_blocks_cli_images()
    {
        var temp = CreateTempDirectory("attoy-ai-attach-vm");
        using var store = ConfigStore.Open(Path.Combine(temp, "config.db"));
        var vault = VaultStore.OpenOrCreate(Path.Combine(temp, "vault.json"), new MemoryKeyStore());
        var settings = new SettingsService(store);
        var catalog = new AiProviderCatalog(store);
        var provider = catalog.Add(new AiProvider { Name = "chat", Endpoint = "https://x.test/v1", Model = "m" });
        vault.SetSecret(provider.ApiKeyVaultName, "sk");
        var conversations = new AiConversationStore(Path.Combine(temp, "ai-conversations.json"));
        try
        {
            var notesPath = Path.Combine(temp, "notes.txt");
            File.WriteAllText(notesPath, "attachment body");
            var client = new CaptureClient();
            var vm = new AiAssistantViewModel(catalog, vault, client, settings: settings, conversations: conversations);
            Assert.IsTrue(vm.AddAttachment(notesPath));
            Assert.IsTrue(vm.HasAttachments);
            StringAssert.Contains(vm.Attachments[0].Summary, "notes.txt");
            vm.InputText = "summarize";
            await vm.SendCommand.ExecuteAsync(null);
            Assert.AreEqual(1, client.Calls);
            var userMessage = client.LastMessages!.Last(m => m.Role == "user");
            Assert.HasCount(1, userMessage.Attachments!);
            Assert.AreEqual("attachment body", userMessage.Attachments![0].Text);
            Assert.IsFalse(vm.HasAttachments);
            StringAssert.Contains(vm.Messages[0].AttachmentsLabel, "notes.txt");
            var saved = conversations.Load().Single();
            StringAssert.Contains(saved.Display[0].AttachmentsLabel, "notes.txt");
            Assert.HasCount(1, saved.AskHistory.Last(m => m.Role == "user").Attachments!);

            var restoredClient = new CaptureClient();
            var restored = new AiAssistantViewModel(catalog, vault, restoredClient, settings: settings, conversations: conversations);
            StringAssert.Contains(restored.Messages[0].AttachmentsLabel, "notes.txt");
            var restoredRequest = restored.BuildRequestMessages("follow up");
            Assert.IsTrue(restoredRequest.Any(m => m.Role == "user" && m.Content == "summarize" &&
                m.Attachments is { Count: 1 } && m.Attachments[0].Text == "attachment body"));

            var pngPath = Path.Combine(temp, "shot.png");
            File.WriteAllBytes(pngPath, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2]);
            var cliProvider = catalog.Add(new AiProvider
            {
                Name = "cli", Kind = AiProviderKind.LocalCli, CliAdapterId = "claude-code", CliPath = Path.Combine(temp, "missing-cli"),
            });
            restored.ReloadProviders();
            restored.SelectedProvider = restored.Providers.Single(item => item.Id == cliProvider.Id);
            Assert.IsTrue(restored.AddAttachment(notesPath));
            var removable = restored.Attachments[0];
            Assert.IsTrue(restored.RemoveAttachment(removable));
            Assert.IsFalse(restored.RemoveAttachment(removable));
            Assert.IsTrue(restored.AddAttachment(pngPath));
            restored.InputText = "describe image";
            await restored.SendCommand.ExecuteAsync(null);
            Assert.AreEqual(0, restoredClient.Calls);
            Assert.IsTrue(restored.HasAttachments);
            StringAssert.Contains(restored.StatusMessage, "图片附件");
            restored.ClearAttachmentsCommand.Execute(null);
            Assert.IsFalse(restored.HasAttachments);
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch (IOException) { }
        }
    }

    [TestMethod]
    public async Task Mentions_resolve_exact_targets_and_include_multiple_non_sensitive_terminal_contexts()
    {
        var targets = new List<AiMentionTarget>
        {
            new("s1", "prod", "SSH"),
            new("s2", "db-main", "SSH"),
            new("s3", "prod2", "本地"),
        };
        var matches = AiMentionParser.FindMentions("compare @prod and @db-main with @prod2 and @[prod]", targets);
        Assert.HasCount(3, matches);
        Assert.AreEqual("prod,db-main,prod2", string.Join(",", matches.Select(m => m.Title)));
        Assert.IsEmpty(AiMentionParser.FindMentions("@production only", targets));
        StringAssert.Contains(AiMentionParser.FormatHint(targets), "@prod");

        var temp = CreateTempDirectory("attoy-ai-mentions");
        using var store = ConfigStore.Open(Path.Combine(temp, "config.db"));
        var settings = new SettingsService(store);
        var services = new AppServices(store, settings, new HostCatalog(store), temp);
        var toolHost = new AiToolHost(services);
        try
        {
            var vault = VaultStore.OpenOrCreate(Path.Combine(temp, "vault.json"), new MemoryKeyStore());
            var catalog = new AiProviderCatalog(store);
            var cliProvider = catalog.Add(new AiProvider
            {
                Name = "cli", Kind = AiProviderKind.LocalCli, CliAdapterId = "claude-code", CliPath = Path.Combine(temp, "claude"),
            });
            string? capturedSystem = null;
            var cliRunner = new AiCliAgentRunner(new AiToolCatalog([]), toolHost, new AiApprovalGate(prompt: null), Path.Combine(temp, "ai-cli"),
                executor: (_, messages, _, _, _) =>
                {
                    capturedSystem = messages.First(m => m.Role == "system").Content;
                    return Task.FromResult(new AiChatResponse("agent ok", 1, 1));
                });
            var vm = new AiAssistantViewModel(
                catalog, vault, new CaptureClient(), settings: settings,
                terminalContext: () => "current screen text",
                cliAgentRunner: cliRunner,
                mentionTargets: () => targets,
                mentionContext: id => id switch { "s1" => "prod screen text", "s2" => "db screen text", "s3" => "prod2 screen text", _ => null });
            StringAssert.Contains(vm.MentionHint, "@prod");
            var askSystem = vm.BuildRequestMessages("please inspect @prod and @db-main").Single(m => m.Role == "system").Content;
            StringAssert.Contains(askSystem, "current screen text");
            StringAssert.Contains(askSystem, "Mentioned terminal («prod»)");
            StringAssert.Contains(askSystem, "prod screen text");
            StringAssert.Contains(askSystem, "Mentioned terminal («db-main»)");
            StringAssert.Contains(askSystem, "db screen text");
            Assert.IsFalse(askSystem.Contains("prod2 screen text", StringComparison.Ordinal));

            settings.Set("ai_agent_mode_approved", true);
            var agentVm = new AiAssistantViewModel(
                catalog, vault, new CaptureClient(), settings: settings,
                terminalContext: () => "current screen text",
                cliAgentRunner: cliRunner,
                mentionTargets: () => targets,
                mentionContext: id => id switch { "s1" => "prod screen text", "s2" => "db screen text", "s3" => "prod2 screen text", _ => null });
            agentVm.SelectedProvider = agentVm.Providers.Single(p => p.Id == cliProvider.Id);
            agentVm.SelectedMode = agentVm.ModeOptions[1];
            agentVm.InputText = "run on @prod and @prod2";
            await agentVm.SendCommand.ExecuteAsync(null);
            Assert.IsNotNull(capturedSystem);
            StringAssert.Contains(capturedSystem, "prod screen text");
            StringAssert.Contains(capturedSystem, "prod2 screen text");
        }
        finally
        {
            toolHost.Dispose();
            services.Dispose();
            try { Directory.Delete(temp, true); } catch (IOException) { }
        }
    }
}
