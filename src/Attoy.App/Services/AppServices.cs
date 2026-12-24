using Attoy.Core.Forwards;
using Attoy.Core.Hosts;
using Attoy.Core.Proxies;
using Attoy.Core.Security;
using Attoy.Core.Settings;
using Attoy.Infrastructure.Storage;
using Attoy.Security;

namespace Attoy.App.Services;

/// <summary>Owns the application's local data store, settings, host catalog and vault.</summary>
public sealed class AppServices : IDisposable
{
    public AppServices(ConfigStore store, SettingsService settings, HostCatalog hosts, string dataDirectory,
        VaultStore? vault = null, string? vaultError = null)
    {
        Store = store;
        Settings = settings;
        Hosts = hosts;
        Forwards = new ForwardCatalog(store);
        JumpRoutes = new JumpRouteCatalog(store);
        ProxyProfiles = new ProxyProfileCatalog(store);
        Keychain = new KeychainCatalog(store);
        SessionState = new SessionStateStore(store);
        Lock = AppLockService.Open(dataDirectory);
        DataDirectory = dataDirectory;
        Vault = vault;
        VaultError = vaultError;
    }

    public ConfigStore Store { get; }
    public SettingsService Settings { get; }
    public HostCatalog Hosts { get; }
    public ForwardCatalog Forwards { get; }
    public JumpRouteCatalog JumpRoutes { get; }
    public ProxyProfileCatalog ProxyProfiles { get; }
    public KeychainCatalog Keychain { get; }
    public SessionStateStore SessionState { get; }
    public AppLockService Lock { get; }
    public string DataDirectory { get; }
    public VaultStore? Vault { get; }
    public string? VaultError { get; }

    public static AppServices OpenDefault()
    {
        var location = Core.Platform.DataDirectory.Current();
        var dir = Core.Platform.DataDirectory.EffectiveDirectory(location);
        Directory.CreateDirectory(dir);
        var store = ConfigStore.OpenShared(Path.Combine(dir, "config.db"));
        var settings = new SettingsService(store);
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
        return new AppServices(store, settings, hosts, dir, vault, vaultError);
    }

    public void Dispose() => Store.Dispose();
}
