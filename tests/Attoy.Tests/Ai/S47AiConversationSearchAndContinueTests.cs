using Attoy.Ai;
using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.Infrastructure.Storage;
using Attoy.Security;

namespace Attoy.Tests.Ai;

[TestClass]
public sealed class S47AiConversationSearchAndContinueTests
{
    private sealed class FakeClient : IAiProviderClient
    {
        public Task<AiChatResponse> CompleteAsync(AiProvider provider, string? apiKey, IReadOnlyList<AiChatMessage> messages,
            IReadOnlyList<AiToolDefinition>? tools = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AiChatResponse("answer", 5, 2));
    }

    private static (string Dir, AiAssistantViewModel Vm, AiConversationStore Store) CreateVm(string prefix)
    {
        var dir = Path.Combine(Path.GetTempPath(), prefix + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var config = ConfigStore.Open(Path.Combine(dir, "config.db"));
        var vault = VaultStore.OpenOrCreate(Path.Combine(dir, "vault.json"), new MemoryKeyStore());
        var catalog = new AiProviderCatalog(config);
        var provider = catalog.Add(new AiProvider { Name = "test", Endpoint = "https://x.test/v1", Model = "m" });
        vault.SetSecret(provider.ApiKeyVaultName, "sk");
        var store = new AiConversationStore(Path.Combine(dir, "ai-conversations.json"));
        var vm = new AiAssistantViewModel(catalog, vault, new FakeClient(), conversations: store);
        return (dir, vm, store);
    }

    [TestMethod]
    public void Conversation_search_filters_by_title_and_message_content_and_restores_on_clear()
    {
        var dir = Path.Combine(Path.GetTempPath(), "attoy-s47-search-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            using var config = ConfigStore.Open(Path.Combine(dir, "config.db"));
            var vault = VaultStore.OpenOrCreate(Path.Combine(dir, "vault.json"), new MemoryKeyStore());
            var catalog = new AiProviderCatalog(config);
            var store = new AiConversationStore(Path.Combine(dir, "ai-conversations.json"));
            var t0 = new DateTimeOffset(2026, 12, 27, 10, 0, 0, TimeSpan.Zero);
            store.Save(new AiConversation("c1", "Alpha Deploy", "ask", t0, t0.AddMinutes(2),
                [new AiStoredMessage("user", "check prod deployment", true), new AiStoredMessage("assistant", "all good", false)], [], []));
            store.Save(new AiConversation("c2", "Beta Logs", "ask", t0, t0.AddMinutes(1),
                [new AiStoredMessage("user", "show local logs", true)], [], []));

            var vm = new AiAssistantViewModel(catalog, vault, new FakeClient(), conversations: store);
            Assert.HasCount(2, vm.Conversations);
            vm.ConversationSearch = "prod";
            Assert.HasCount(1, vm.Conversations);
            Assert.AreEqual("Alpha Deploy", vm.Conversations[0].Title);
            Assert.IsTrue(vm.HasConversationSearch);
            Assert.IsFalse(vm.HasNoConversationSearchResults);

            vm.ConversationSearch = "LOCAL LOGS";
            Assert.HasCount(1, vm.Conversations);
            Assert.AreEqual("Beta Logs", vm.Conversations[0].Title);
            Assert.AreEqual("c2", vm.SelectedConversation!.Id);

            vm.ConversationSearch = "no-such-conversation";
            Assert.IsEmpty(vm.Conversations);
            Assert.IsTrue(vm.HasNoConversationSearchResults);
            StringAssert.Contains(vm.ConversationEmptyHint, "没有匹配");

            vm.ConversationSearch = string.Empty;
            Assert.HasCount(2, vm.Conversations);
            Assert.IsFalse(vm.HasNoConversationSearchResults);
            Assert.IsFalse(vm.HasConversationSearch);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    [TestMethod]
    public async Task Continue_from_message_creates_branch_with_selected_message_prefix_and_seed_history()
    {
        var (dir, vm, store) = CreateVm("attoy-s47-continue");
        try
        {
            vm.InputText = "first question";
            await vm.SendCommand.ExecuteAsync(null);
            Assert.HasCount(2, vm.Messages);
            Assert.HasCount(1, store.Load());

            var first = vm.Messages[0];
            var answer = vm.Messages[1];
            Assert.IsTrue(first.CanContinue);
            Assert.IsTrue(answer.CanContinue);
            Assert.IsFalse(new AiChatMessageView("tool", "t", false).CanContinue);
            Assert.IsFalse(new AiChatMessageView("error", "e", false).CanContinue);

            Assert.IsTrue(vm.ContinueFromMessage(answer));
            Assert.HasCount(2, store.Load());
            Assert.HasCount(2, vm.Messages);
            StringAssert.StartsWith(vm.ConversationTitle, "继续：answer");
            StringAssert.Contains(vm.StatusMessage, "新会话分支");
            var request = vm.BuildRequestMessages("follow up");
            Assert.IsTrue(request.Any(m => m.Content == "first question"));
            Assert.IsTrue(request.Any(m => m.Content == "answer"));

            Assert.IsTrue(vm.ContinueFromMessage(vm.Messages[0]));
            Assert.HasCount(3, store.Load());
            Assert.HasCount(1, vm.Messages);
            StringAssert.StartsWith(vm.ConversationTitle, "继续：first question");

            // A search that hides the current conversation is cleared after branching.
            vm.ConversationSearch = "zzz-not-found";
            Assert.IsTrue(vm.HasNoConversationSearchResults);
            Assert.IsTrue(vm.ContinueFromMessage(vm.Messages[0]));
            Assert.AreEqual(string.Empty, vm.ConversationSearch);
            Assert.HasCount(4, store.Load());
            Assert.IsTrue(vm.Conversations.Any(c => c.Title.StartsWith("继续：", StringComparison.Ordinal)));

            Assert.IsFalse(vm.ContinueFromMessage(new AiChatMessageView("error", "bad", false)));
            StringAssert.Contains(vm.StatusMessage, "只能基于");
            Assert.IsFalse(vm.ContinueFromMessage(null));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}
