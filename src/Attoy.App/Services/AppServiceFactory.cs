using Attoy.Core.Hosts;
using Attoy.Core.Settings;
using Attoy.Infrastructure.Logging;
using Attoy.Infrastructure.Storage;
using Attoy.Security;

namespace Attoy.App.Services;

/// <summary>Application composition root: wires storage, settings, vault and runtime services.</summary>
public static class AppServiceFactory
{
    public static AppServices Create(ConfigStore store, SettingsService settings, HostCatalog hosts, string dataDirectory,
        VaultStore? vault = null, string? vaultError = null) =>
        new(store, settings, hosts, dataDirectory, vault, vaultError);

    public static AppServices OpenDirectory(string directory)
    {
        var dir = Path.GetFullPath(directory);
        Directory.CreateDirectory(dir);
        AppLog.Initialize(dir);
        AppLog.Info("app", $"opening data directory {dir}");
        var store = ConfigStore.OpenShared(Path.Combine(dir, "config.db"));
        SettingsService? settings = null;
        try
        {
            settings = new SettingsService(store);
            try { LogRetentionService.Prune(Path.Combine(dir, "logs"), settings.GetInt("log_retention_days")); } catch (Exception) { }
            var hosts = new HostCatalog(store);
            VaultStore? vault = null;
            string? vaultError = null;
            try
            {
                vault = VaultStore.OpenOrCreate(Path.Combine(dir, "vault.json"), PlatformKeyStore.CreateDefault(dir));
            }
            catch (Exception ex) when (ex is VaultException or IOException or UnauthorizedAccessException)
            {
                vaultError = ex.Message;
            }
            return Create(store, settings, hosts, dir, vault, vaultError);
        }
        catch
        {
            store.Dispose();
            throw;
        }
    }
}
