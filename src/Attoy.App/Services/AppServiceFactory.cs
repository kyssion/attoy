using Attoy.Ai;
using Attoy.Core.Forwards;
using Attoy.Core.Hosts;
using Attoy.Core.Highlights;
using Attoy.Core.History;
using Attoy.Core.Identities;
using Attoy.Core.Proxies;
using Attoy.Core.Security;
using Attoy.Core.Settings;
using Attoy.Core.Snippets;
using Attoy.Core.Triggers;
using Attoy.Core.Workspaces;
using Attoy.Import;
using Attoy.Infrastructure.Logging;
using Attoy.Infrastructure.Storage;
using Attoy.Mcp;
using Attoy.Notes;
using Attoy.Security;

namespace Attoy.App.Services;

/// <summary>Complete immutable-ish service graph assembled by the application composition root.</summary>
internal sealed record AppServicesCore(
    ConfigStore Store, SettingsService Settings, HostCatalog Hosts, string DataDirectory,
    VaultStore? Vault, string? VaultError,
    ForwardCatalog Forwards, JumpRouteCatalog JumpRoutes, ProxyProfileCatalog ProxyProfiles,
    KeychainCatalog Keychain, HighlightCatalog Highlights, TriggerCatalog Triggers,
    IdentityCatalog Identities, AutofillCatalog AutofillRules, AiProviderCatalog AiProviders,
    IAiProviderClient AiClient, NoteRepository Notes, SnippetCatalog Snippets,
    WorkspaceCatalog Workspaces, HostImportService Imports, SshConfigSyncService SshConfigSync,
    SessionStateStore SessionState, FileBookmarkStore FileBookmarks, TransferHistoryStore TransferHistory,
    SessionLogStore SessionLogs, McpTokenStore McpTokens, CommandHistoryStore CommandHistory,
    AppLockService Lock, AppBackgroundTasks BackgroundTasks, AppEventBus Events);

/// <summary>Application composition root: wires storage, settings, vault and runtime services.</summary>
public static class AppServiceFactory
{
    internal static AppServicesCore CreateCore(ConfigStore store, SettingsService settings, HostCatalog hosts, string dataDirectory,
        VaultStore? vault, string? vaultError)
    {
        return new AppServicesCore(
            Store: store,
            Settings: settings,
            Hosts: hosts,
            DataDirectory: dataDirectory,
            Vault: vault,
            VaultError: vaultError,
            Forwards: new ForwardCatalog(store),
            JumpRoutes: new JumpRouteCatalog(store),
            ProxyProfiles: new ProxyProfileCatalog(store),
            Keychain: new KeychainCatalog(store),
            Highlights: new HighlightCatalog(store),
            Triggers: new TriggerCatalog(store),
            Identities: new IdentityCatalog(store),
            AutofillRules: new AutofillCatalog(store),
            AiProviders: new AiProviderCatalog(store),
            AiClient: new HttpAiProviderClient(cliWorkspaceRoot: Path.Combine(dataDirectory, "ai-cli")),
            Notes: new NoteRepository(store),
            Snippets: new SnippetCatalog(store),
            Workspaces: new WorkspaceCatalog(store),
            Imports: new HostImportService(hosts),
            SshConfigSync: new SshConfigSyncService(hosts, store),
            SessionState: new SessionStateStore(store),
            FileBookmarks: new FileBookmarkStore(store),
            TransferHistory: new TransferHistoryStore(store),
            SessionLogs: new SessionLogStore(Path.Combine(dataDirectory, "session-log.db")),
            McpTokens: new McpTokenStore(Path.Combine(dataDirectory, "mcp-tokens.json")),
            CommandHistory: new CommandHistoryStore(Path.Combine(dataDirectory, "command-history.json")),
            Lock: AppLockService.Open(dataDirectory),
            BackgroundTasks: new AppBackgroundTasks(),
            Events: new AppEventBus());
    }

    public static AppServices Create(ConfigStore store, SettingsService settings, HostCatalog hosts, string dataDirectory,
        VaultStore? vault = null, string? vaultError = null) =>
        new(CreateCore(store, settings, hosts, dataDirectory, vault, vaultError));

    public static AppServices OpenDirectory(string directory)
    {
        var dir = Path.GetFullPath(directory);
        Directory.CreateDirectory(dir);
        AppLog.Initialize(dir);
        AppLog.Info("app", $"opening data directory {dir}");
        var store = ConfigStore.OpenShared(Path.Combine(dir, "config.db"));
        try
        {
            var settings = new SettingsService(store);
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
