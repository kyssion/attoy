using Attoy.Ai;
using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.Infrastructure.Storage;
using Attoy.Security;

namespace Attoy.Tests.Ai;

[TestClass]
public sealed class AiConversationTests
{
    private sealed class FakeClient : IAiProviderClient
    {
        public Task<AiChatResponse> CompleteAsync(AiProvider provider, string? apiKey, IReadOnlyList<AiChatMessage> messages,
            IReadOnlyList<AiToolDefinition>? tools = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AiChatResponse("answer", 5, 2));
    }

    [TestMethod]
    public void Store_saves_updates_orders_caps_and_deletes_conversations()
    {
        var dir = Path.Combine(Path.GetTempPath(), "attoy-conv-store-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "ai-conversations.json");
        var store = new AiConversationStore(path, maxConversations: 2);
        var t0 = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var a = new AiConversation("c1", "one", "ask", t0, t0, [new AiStoredMessage("user", "hi", true)], [], []);
        var b = new AiConversation("c2", "two", "ask", t0, t0.AddMinutes(1), [], [], []);
        var c = new AiConversation("c3", "three", "ask", t0, t0.AddMinutes(2), [], [], []);
        store.Save(a);
        store.Save(b);
        Assert.AreEqual("c2", store.Load()[0].Id);
        store.Save(a with { Title = "one-updated", UpdatedAt = t0.AddMinutes(3) });
        Assert.AreEqual("one-updated", store.Load()[0].Title);
        store.Save(c);
        Assert.HasCount(2, store.Load());
        Assert.IsNull(store.Get("c2"));
        Assert.IsTrue(store.Delete("c1"));
        Assert.IsFalse(store.Delete("missing"));
        try { Directory.Delete(dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public async Task Assistant_persists_renames_copies_and_deletes_conversations()
    {
        var dir = Path.Combine(Path.GetTempPath(), "attoy-conv-vm-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        using var config = ConfigStore.Open(Path.Combine(dir, "config.db"));
        var vault = VaultStore.OpenOrCreate(Path.Combine(dir, "vault.json"), new MemoryKeyStore());
        var catalog = new AiProviderCatalog(config);
        var provider = catalog.Add(new AiProvider { Name = "test", Endpoint = "https://x.test/v1", Model = "m" });
        vault.SetSecret(provider.ApiKeyVaultName, "sk");
        var store = new AiConversationStore(Path.Combine(dir, "ai-conversations.json"));
        var vm = new AiAssistantViewModel(catalog, vault, new FakeClient(), conversations: store);
        vm.InputText = "first question";
        await vm.SendCommand.ExecuteAsync(null);
        var saved = store.Load().Single();
        Assert.AreEqual("first question", saved.Title);
        Assert.HasCount(2, saved.Display);
        Assert.IsTrue(vm.HasConversations);

        vm.ConversationTitle = "renamed";
        vm.RenameConversationCommand.Execute(null);
        Assert.AreEqual("renamed", store.Load().Single().Title);

        vm.CopyConversationCommand.Execute(null);
        Assert.HasCount(2, store.Load());
        StringAssert.Contains(vm.ConversationTitle, "副本");

        var beforeDelete = store.Load().Count;
        vm.DeleteConversationCommand.Execute(null);
        Assert.HasCount(beforeDelete - 1, store.Load());
        try { Directory.Delete(dir, true); } catch (IOException) { }
    }
}
