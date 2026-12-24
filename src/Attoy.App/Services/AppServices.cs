using Attoy.Core.Hosts;
using Attoy.Core.Platform;
using Attoy.Core.Settings;
using Attoy.Infrastructure.Storage;

namespace Attoy.App.Services;

/// <summary>Owns the application's local data store and services.</summary>
public sealed class AppServices : IDisposable
{
    private AppServices(ConfigStore store, SettingsService settings, HostCatalog hosts, string dataDirectory)
    {
        Store = store;
        Settings = settings;
        Hosts = hosts;
        DataDirectory = dataDirectory;
    }

    public ConfigStore Store { get; }
    public SettingsService Settings { get; }
    public HostCatalog Hosts { get; }
    public string DataDirectory { get; }

    public static AppServices OpenDefault()
    {
        var location = Core.Platform.DataDirectory.Current();
        var dir = Core.Platform.DataDirectory.EffectiveDirectory(location);
        Directory.CreateDirectory(dir);
        var store = ConfigStore.OpenShared(Path.Combine(dir, "config.db"));
        return new AppServices(store, new SettingsService(store), new HostCatalog(store), dir);
    }

    public void Dispose() => Store.Dispose();
}
