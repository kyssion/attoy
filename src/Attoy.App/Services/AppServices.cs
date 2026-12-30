using Attoy.Ai;
using Attoy.Core.Forwards;
using Attoy.Core.Hosts;
using Attoy.Core.Proxies;
using Attoy.Core.Security;
using Attoy.Core.Highlights;
using Attoy.Core.History;
using Attoy.Core.Identities;
using Attoy.Core.Settings;
using Attoy.Core.Snippets;
using Attoy.Core.Triggers;
using Attoy.Core.Workspaces;
using Attoy.Import;
using Attoy.Notes;
using Attoy.Mcp;
using Attoy.Infrastructure.Logging;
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
        Highlights = new HighlightCatalog(store);
        Triggers = new TriggerCatalog(store);
        Identities = new IdentityCatalog(store);
        AutofillRules = new AutofillCatalog(store);
        AiProviders = new AiProviderCatalog(store);
        AiClient = new HttpAiProviderClient(cliWorkspaceRoot: Path.Combine(dataDirectory, "ai-cli"));
        Notes = new NoteRepository(store);
        Snippets = new SnippetCatalog(store);
        Workspaces = new WorkspaceCatalog(store);
        Imports = new HostImportService(hosts);
        SshConfigSync = new SshConfigSyncService(hosts, store);
        SessionState = new SessionStateStore(store);
        FileBookmarks = new FileBookmarkStore(store);
        TransferHistory = new TransferHistoryStore(store);
        SessionLogs = new SessionLogStore(Path.Combine(dataDirectory, "session-log.db"));
        McpTokens = new McpTokenStore(Path.Combine(dataDirectory, "mcp-tokens.json"));
        CommandHistory = new CommandHistoryStore(Path.Combine(dataDirectory, "command-history.json"));
        Lock = AppLockService.Open(dataDirectory);
        BackgroundTasks = new AppBackgroundTasks();
        Events = new AppEventBus();
        BackgroundTasks.Changed += () =>
        {
            var last = BackgroundTasks.LastTask;
            var active = BackgroundTasks.ActiveCount > 0;
            Events.Publish(new AppTaskChangedEvent(
                active && BackgroundTasks.ActiveTaskName.Length > 0 ? BackgroundTasks.ActiveTaskName : last?.Name ?? "task",
                active ? "running" : last?.Status ?? "idle",
                BackgroundTasks.ActiveCount,
                BackgroundTasks.CompletedCount,
                BackgroundTasks.FailedCount));
        };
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
    public HighlightCatalog Highlights { get; }
    public TriggerCatalog Triggers { get; }
    public IdentityCatalog Identities { get; }
    public AutofillCatalog AutofillRules { get; }
    public AiProviderCatalog AiProviders { get; }
    public IAiProviderClient AiClient { get; }
    public NoteRepository Notes { get; }
    public SnippetCatalog Snippets { get; }
    public WorkspaceCatalog Workspaces { get; }
    public HostImportService Imports { get; }
    public SshConfigSyncService SshConfigSync { get; }
    public SessionStateStore SessionState { get; }
    public FileBookmarkStore FileBookmarks { get; }
    public TransferHistoryStore TransferHistory { get; }
    public SessionLogStore SessionLogs { get; }
    public McpTokenStore McpTokens { get; }
    public CommandHistoryStore CommandHistory { get; }
    public AppLockService Lock { get; }
    public AppBackgroundTasks BackgroundTasks { get; }
    public AppEventBus Events { get; }
    public string DataDirectory { get; }
    public VaultStore? Vault { get; }
    public string? VaultError { get; }

    public static AppServices OpenDefault()
    {
        var location = Core.Platform.DataDirectory.Current();
        var dir = Core.Platform.DataDirectory.EffectiveDirectory(location);
        return OpenDirectory(dir);
    }

    /// <summary>Opens services for an explicit data directory (used by headless CLI modes such as mcp-serve).</summary>
    public static AppServices OpenDirectory(string directory) => AppServiceFactory.OpenDirectory(directory);

    public void Dispose()
    {
        try { BackgroundTasks.Dispose(); } catch (Exception) { }
        try { SessionLogs.Dispose(); } catch (Exception) { }
        Store.Dispose();
    }
}
