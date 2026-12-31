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
using Attoy.Infrastructure.Storage;
using Attoy.Infrastructure.Logging;
using Attoy.Security;

namespace Attoy.App.Services;

/// <summary>Owns the application's local data store, settings, host catalog and runtime services.</summary>
public sealed class AppServices : IDisposable
{
    /// <summary>Compatibility constructor; delegates all service graph construction to AppServiceFactory.</summary>
    public AppServices(ConfigStore store, SettingsService settings, HostCatalog hosts, string dataDirectory,
        VaultStore? vault = null, string? vaultError = null)
        : this(AppServiceFactory.CreateCore(store, settings, hosts, dataDirectory, vault, vaultError))
    {
    }

    internal AppServices(AppServicesCore core)
    {
        Store = core.Store;
        Settings = core.Settings;
        Hosts = core.Hosts;
        Forwards = core.Forwards;
        JumpRoutes = core.JumpRoutes;
        ProxyProfiles = core.ProxyProfiles;
        Keychain = core.Keychain;
        Highlights = core.Highlights;
        Triggers = core.Triggers;
        Identities = core.Identities;
        AutofillRules = core.AutofillRules;
        AiProviders = core.AiProviders;
        AiClient = core.AiClient;
        Notes = core.Notes;
        Snippets = core.Snippets;
        Workspaces = core.Workspaces;
        Imports = core.Imports;
        SshConfigSync = core.SshConfigSync;
        SessionState = core.SessionState;
        FileBookmarks = core.FileBookmarks;
        TransferHistory = core.TransferHistory;
        SessionLogs = core.SessionLogs;
        McpTokens = core.McpTokens;
        CommandHistory = core.CommandHistory;
        Lock = core.Lock;
        BackgroundTasks = core.BackgroundTasks;
        Events = core.Events;
        DataDirectory = core.DataDirectory;
        Vault = core.Vault;
        VaultError = core.VaultError;
        BackgroundTasks.Changed += PublishTaskChanged;
    }

    private void PublishTaskChanged()
    {
        var last = BackgroundTasks.LastTask;
        var running = BackgroundTasks.ActiveTasks.FirstOrDefault();
        var status = running is not null ? "running"
            : BackgroundTasks.QueuedCount > 0 ? "queued"
            : last?.Status ?? "idle";
        Events.Publish(new AppTaskChangedEvent(
            running?.Name ?? last?.Name ?? "task",
            status,
            BackgroundTasks.ActiveCount,
            BackgroundTasks.CompletedCount,
            BackgroundTasks.FailedCount,
            BackgroundTasks.QueuedCount,
            running?.Id ?? Guid.Empty,
            running is null && last?.Status == "failed" ? last.Error : string.Empty));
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
        BackgroundTasks.Changed -= PublishTaskChanged;
        try { BackgroundTasks.Dispose(); } catch (Exception) { }
        try { SessionLogs.Dispose(); } catch (Exception) { }
        Store.Dispose();
    }
}
