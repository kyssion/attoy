using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.Core.Hosts;
using Attoy.Core.Settings;
using Attoy.Infrastructure.Storage;

namespace Attoy.Tests.Ai;

[TestClass]
public sealed class AiTransferToolsTests
{
    [TestMethod]
    public async Task Upload_download_stay_inside_authorized_local_root()
    {
        var dir = Path.Combine(Path.GetTempPath(), "attoy-ai-transfer-" + Guid.NewGuid().ToString("N"));
        var root = Path.Combine(dir, "root");
        var remoteDir = Path.Combine(dir, "remote");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(remoteDir);
        var source = Path.Combine(root, "source.txt");
        File.WriteAllText(source, "upload me");
        using var store = ConfigStore.Open(Path.Combine(dir, "config.db"));
        var settings = new SettingsService(store);
        settings.Set("ai_transfer_root", root);
        var services = new AppServices(store, settings, new HostCatalog(store), dir);
        var host = new AiToolHost(services, fileBackendProvider: _ => Task.FromResult<IFileBackend?>(new LocalFileBackend()));
        try
        {
            var upload = new SftpUploadTool();
            var remotePath = Path.Combine(remoteDir, "uploaded.txt");
            var uploaded = await upload.ExecuteAsync(host, "{\"local_path\":\"source.txt\",\"remote_path\":" + System.Text.Json.JsonSerializer.Serialize(remotePath) + "}");
            Assert.IsTrue(uploaded.Success, uploaded.Output);
            Assert.AreEqual("upload me", File.ReadAllText(remotePath));

            var context = new SettingsPageViewModel(settings, _ => { });
            context.Ai.AiTransferRoot = root;
            Assert.AreEqual(root, settings.GetString("ai_transfer_root"));

            var download = new SftpDownloadTool();
            var localRel = Path.Combine("nested", "downloaded.txt");
            var downloaded = await download.ExecuteAsync(host, "{\"remote_path\":" + System.Text.Json.JsonSerializer.Serialize(remotePath) + ",\"local_path\":" + System.Text.Json.JsonSerializer.Serialize(localRel) + "}");
            Assert.IsTrue(downloaded.Success, downloaded.Output);
            Assert.AreEqual("upload me", File.ReadAllText(Path.Combine(root, localRel)));

            // Existing target is never overwritten.
            Assert.IsFalse((await download.ExecuteAsync(host, "{\"remote_path\":" + System.Text.Json.JsonSerializer.Serialize(remotePath) + ",\"local_path\":" + System.Text.Json.JsonSerializer.Serialize(localRel) + "}")).Success);
            // Escapes from the transfer root are rejected.
            Assert.IsFalse((await upload.ExecuteAsync(host, "{\"local_path\":\"../outside.txt\",\"remote_path\":" + System.Text.Json.JsonSerializer.Serialize(remotePath) + "}")).Success);
            var outside = Path.Combine(dir, "outside.txt");
            File.WriteAllText(outside, "nope");
            Assert.IsFalse((await upload.ExecuteAsync(host, "{\"local_path\":" + System.Text.Json.JsonSerializer.Serialize(outside) + ",\"remote_path\":" + System.Text.Json.JsonSerializer.Serialize(remotePath) + "}")).Success);
            settings.Set("ai_transfer_root", "");
            var disabled = await upload.ExecuteAsync(host, "{\"local_path\":\"source.txt\",\"remote_path\":" + System.Text.Json.JsonSerializer.Serialize(remotePath) + "}");
            Assert.IsFalse(disabled.Success);
            StringAssert.Contains(disabled.Output, "未配置");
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
