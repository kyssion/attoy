using Attoy.Ai;
using Attoy.App.Services;
using Attoy.Core.Forwards;
using Attoy.Core.Hosts;
using Attoy.Core.Settings;
using Attoy.Infrastructure.Storage;

namespace Attoy.Tests.Ai;

[TestClass]
public sealed class AiForwardToolsTests
{
    [TestMethod]
    public async Task Forward_create_update_and_remove_tools_manage_saved_rules_safely()
    {
        var dir = Path.Combine(Path.GetTempPath(), "attoy-ai-forward-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        using var store = ConfigStore.Open(Path.Combine(dir, "config.db"));
        var services = new AppServices(store, new SettingsService(store), new HostCatalog(store), dir);
        var host = new HostCatalog(store).Add(new Host { Label = "prod", Address = "10.0.0.3", Port = 22, User = "u" });
        var toolHost = new AiToolHost(services);
        try
        {
            var create = new ForwardCreateTool();
            Assert.AreEqual(AiRiskLevel.Medium, create.BaseRisk);
            var bad = await create.ExecuteAsync(toolHost, "{\"name\":\"x\",\"host_id\":\"missing\",\"type\":\"local\",\"bind_port\":8080,\"target_host\":\"127.0.0.1\",\"target_port\":80}");
            Assert.IsFalse(bad.Success);
            var badType = await create.ExecuteAsync(toolHost, "{\"name\":\"x\",\"host_id\":\"" + host.Id + "\",\"type\":\"udp\",\"bind_port\":8080}");
            Assert.IsFalse(badType.Success);

            var created = await create.ExecuteAsync(toolHost, "{\"name\":\"web\",\"host_id\":\"" + host.Id + "\",\"type\":\"local\",\"bind_address\":\"127.0.0.1\",\"bind_port\":8080,\"target_host\":\"127.0.0.1\",\"target_port\":80,\"auto_start\":false}");
            Assert.IsTrue(created.Success, created.Output);
            var rule = services.Forwards.List().Single();
            Assert.AreEqual("web", rule.Name);
            Assert.AreEqual(8080, rule.BindPort);
            Assert.AreEqual(80, rule.TargetPort);

            var update = new ForwardUpdateTool();
            Assert.AreEqual(AiRiskLevel.Medium, update.BaseRisk);
            var updated = await update.ExecuteAsync(toolHost, "{\"id\":\"" + rule.Id + "\",\"bind_port\":9090,\"name\":\"web2\"}");
            Assert.IsTrue(updated.Success, updated.Output);
            var changed = services.Forwards.Get(rule.Id)!;
            Assert.AreEqual("web2", changed.Name);
            Assert.AreEqual(9090, changed.BindPort);
            Assert.AreEqual("127.0.0.1", changed.TargetHost);
            Assert.IsFalse((await update.ExecuteAsync(toolHost, "{\"id\":\"missing\"}")).Success);

            var remove = new ForwardRemoveTool();
            Assert.AreEqual(AiRiskLevel.High, remove.BaseRisk);
            var removed = await remove.ExecuteAsync(toolHost, "{\"id\":\"" + rule.Id + "\"}");
            Assert.IsTrue(removed.Success, removed.Output);
            Assert.IsEmpty(services.Forwards.List());
            Assert.IsFalse((await remove.ExecuteAsync(toolHost, "{}")).Success);
            Assert.AreEqual(AiRiskLevel.High, AiRiskClassifier.ClassifyTool("forward_remove"));
        }
        finally
        {
            toolHost.Dispose();
            services.Dispose();
            store.Dispose();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}
