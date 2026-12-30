using System.Collections.ObjectModel;
using Attoy.Core.Settings;
using Attoy.Infrastructure.Storage;
using Attoy.Security;
using Attoy.Sync;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Attoy.App.ViewModels;

public sealed partial class SyncScopeItem : ObservableObject
{
    public SyncScope Scope { get; init; }
    public string Label { get; init; } = string.Empty;
    [ObservableProperty] private bool _isEnabled = true;
}

/// <summary>Dedicated settings category view-model for encrypted backup and record-level sync.</summary>
public sealed partial class BackupSyncSettingsViewModel : ObservableObject
{
    private const string WebDavPasswordSecret = "sync:webdav-password";
    private const string EncryptionPasswordSecret = "sync:encryption";
    private const string S3SecretSecret = "sync:s3-secret";
    private const string GistTokenSecret = "sync:gist-token";
    private const string GiteeTokenSecret = "sync:gitee-token";
    private const string GiteaTokenSecret = "sync:gitea-token";
    private const string GitLabTokenSecret = "sync:gitlab-token";
    private readonly SettingsService _settings;
    private readonly Attoy.Security.VaultStore? _vault;
    private readonly ConfigStore? _store;
    private readonly Action<string, object> _setSetting;
    private readonly Func<string, List<string>> _readStringList;
    private readonly Func<string> _dataDirectoryProvider;
    private readonly Action _refreshFromSettings;
    private string DataDirectory => _dataDirectoryProvider();

    public BackupSyncSettingsViewModel(SettingsService settings, Attoy.Security.VaultStore? vault, ConfigStore? store,
        Action<string, object> setSetting, Func<string, List<string>> readStringList,
        Func<string> dataDirectoryProvider, Action refreshFromSettings)
    {
        _settings = settings;
        _vault = vault;
        _store = store;
        _setSetting = setSetting;
        _readStringList = readStringList;
        _dataDirectoryProvider = dataDirectoryProvider;
        _refreshFromSettings = refreshFromSettings;
        Initialize();
    }

    public IReadOnlyList<ThemeOption> SyncBackendOptions { get; private set; } = [];
    public ObservableCollection<SyncScopeItem> SyncScopes { get; } = [];
    [ObservableProperty] private ThemeOption _selectedSyncBackend = new(string.Empty, "未配置");
    [ObservableProperty] private string _syncWebDavUrl = string.Empty;
    [ObservableProperty] private string _syncWebDavPath = "attoy-sync.bin";
    [ObservableProperty] private string _syncWebDavUsername = string.Empty;
    [ObservableProperty] private string _syncWebDavPassword = string.Empty;
    [ObservableProperty] private bool _syncWebDavAllowInsecure;
    [ObservableProperty] private string _syncS3Endpoint = string.Empty;
    [ObservableProperty] private string _syncS3Region = "us-east-1";
    [ObservableProperty] private string _syncS3Bucket = string.Empty;
    [ObservableProperty] private string _syncS3Key = "attoy/backup.attoybak";
    [ObservableProperty] private string _syncS3AccessKey = string.Empty;
    [ObservableProperty] private string _syncS3SecretKey = string.Empty;
    [ObservableProperty] private bool _syncS3PathStyle;
    [ObservableProperty] private bool _syncS3AllowInsecure;
    [ObservableProperty] private string _syncGistId = string.Empty;
    [ObservableProperty] private string _syncGistFile = "attoy-sync.bin";
    [ObservableProperty] private string _syncGistApi = string.Empty;
    [ObservableProperty] private string _syncGistToken = string.Empty;
    [ObservableProperty] private string _syncRepoServer = string.Empty;
    [ObservableProperty] private string _syncRepoRepository = string.Empty;
    [ObservableProperty] private string _syncRepoBranch = "main";
    [ObservableProperty] private string _syncRepoPath = "attoy/sync.bin";
    [ObservableProperty] private string _syncRepoToken = string.Empty;
    [ObservableProperty] private string _syncEncryptionPassword = string.Empty;
    [ObservableProperty] private bool _syncAuto;
    [ObservableProperty] private string _syncStatusMessage = string.Empty;
    [ObservableProperty] private string _backupStatusMessage = string.Empty;

    public bool HasSyncStatus => !string.IsNullOrWhiteSpace(SyncStatusMessage);
    public bool HasBackupStatus => !string.IsNullOrWhiteSpace(BackupStatusMessage);
    public bool IsWebDavBackend => SelectedSyncBackend?.Value == "webdav";
    public bool IsS3Backend => SelectedSyncBackend?.Value == "s3";
    public bool IsGistBackend => SelectedSyncBackend?.Value is "gist" or "gitee";
    public bool IsRepoBackend => SelectedSyncBackend?.Value is "gitea" or "gitlab";
    public string GistTokenLabel => SelectedSyncBackend?.Value == "gitee" ? "Gitee Token" : "GitHub Token";
    public string RepoTokenLabel => SelectedSyncBackend?.Value == "gitlab" ? "GitLab Token" : "Gitea Token";
    public event Action? BackupImported;
    public event Action? SyncCompleted;

    partial void OnSyncStatusMessageChanged(string value) => OnPropertyChanged(nameof(HasSyncStatus));
    partial void OnBackupStatusMessageChanged(string value) => OnPropertyChanged(nameof(HasBackupStatus));
    partial void OnSelectedSyncBackendChanged(ThemeOption value)
    {
        OnPropertyChanged(nameof(IsWebDavBackend));
        OnPropertyChanged(nameof(IsS3Backend));
        OnPropertyChanged(nameof(IsGistBackend));
        OnPropertyChanged(nameof(IsRepoBackend));
        OnPropertyChanged(nameof(GistTokenLabel));
        OnPropertyChanged(nameof(RepoTokenLabel));
    }

    public void Initialize()
    {
        SyncBackendOptions =
        [
            new ThemeOption(string.Empty, "未配置"),
            new ThemeOption("webdav", "WebDAV"),
            new ThemeOption("s3", "S3 兼容存储"),
            new ThemeOption("gist", "GitHub Gist"),
            new ThemeOption("gitee", "Gitee 代码片段"),
            new ThemeOption("gitea", "Gitea / Forgejo"),
            new ThemeOption("gitlab", "GitLab"),
        ];
        SyncScopes.Clear();
        SyncScopes.Add(new SyncScopeItem { Scope = SyncScope.Settings, Label = "设置（共享设置）" });
        SyncScopes.Add(new SyncScopeItem { Scope = SyncScope.Hosts, Label = "主机" });
        SyncScopes.Add(new SyncScopeItem { Scope = SyncScope.Snippets, Label = "快捷命令" });
        SyncScopes.Add(new SyncScopeItem { Scope = SyncScope.Highlights, Label = "高亮规则" });
        SyncScopes.Add(new SyncScopeItem { Scope = SyncScope.Triggers, Label = "输出触发器" });
        SyncScopes.Add(new SyncScopeItem { Scope = SyncScope.JumpRoutes, Label = "跳板路由" });
        SyncScopes.Add(new SyncScopeItem { Scope = SyncScope.Forwards, Label = "端口转发" });
        SyncScopes.Add(new SyncScopeItem { Scope = SyncScope.ProxyProfiles, Label = "代理配置" });
        SyncScopes.Add(new SyncScopeItem { Scope = SyncScope.WorkspaceTemplates, Label = "工作区模板" });
        SyncScopes.Add(new SyncScopeItem { Scope = SyncScope.Keychain, Label = "密钥链（仅元数据/公钥）" });
        SyncScopes.Add(new SyncScopeItem { Scope = SyncScope.Identities, Label = "身份与自动填充规则" });
        SyncScopes.Add(new SyncScopeItem { Scope = SyncScope.AiProviders, Label = "AI 服务商配置" });
        SyncScopes.Add(new SyncScopeItem { Scope = SyncScope.Notes, Label = "笔记" });
        SyncScopes.Add(new SyncScopeItem { Scope = SyncScope.FileBookmarks, Label = "文件书签" });
        RefreshControls();
    }

    public void RefreshControls()
    {
        try
        {
            var backend = _settings.GetString("sync_backend");
            SelectedSyncBackend = SyncBackendOptions.FirstOrDefault(o => o.Value == backend) ?? SyncBackendOptions[0];
            SyncWebDavUrl = _settings.GetString("sync_webdav_url");
            SyncWebDavPath = _settings.GetString("sync_webdav_path");
            SyncWebDavUsername = _settings.GetString("sync_webdav_username");
            SyncWebDavAllowInsecure = _settings.GetBool("sync_webdav_allow_insecure");
            SyncS3Endpoint = _settings.GetString("sync_s3_endpoint");
            SyncS3Region = _settings.GetString("sync_s3_region");
            SyncS3Bucket = _settings.GetString("sync_s3_bucket");
            SyncS3Key = _settings.GetString("sync_s3_key");
            SyncS3AccessKey = _settings.GetString("sync_s3_access_key");
            SyncS3PathStyle = _settings.GetBool("sync_s3_path_style");
            SyncS3AllowInsecure = _settings.GetBool("sync_s3_allow_insecure");
            SyncGistId = _settings.GetString("sync_gist_id");
            SyncGistFile = _settings.GetString("sync_gist_file");
            SyncGistApi = _settings.GetString("sync_gist_api");
            SyncRepoServer = _settings.GetString("sync_repo_server");
            SyncRepoRepository = _settings.GetString("sync_repo_repository");
            SyncRepoBranch = _settings.GetString("sync_repo_branch");
            SyncRepoPath = _settings.GetString("sync_repo_path");
            SyncAuto = _settings.GetBool("sync_auto");
            var storedScopes = _readStringList("sync_scopes");
            foreach (var item in SyncScopes)
                item.IsEnabled = storedScopes.Count == 0 || storedScopes.Contains(item.Scope.ToString(), StringComparer.Ordinal);
        }
        catch (Exception)
        {
            // Keep current controls if settings cannot be read.
        }
    }

    private SyncScope ReadSyncScopes()
    {
        var enabled = SyncScopes.Where(item => item.IsEnabled).ToList();
        if (enabled.Count == 0) return SyncScope.None;
        var result = SyncScope.None;
        foreach (var item in enabled) result |= item.Scope;
        return result;
    }

    public string? ReadVaultSecret(string name)
    {
        try
        {
            return _vault is { IsUnlocked: true } ? _vault.GetSecret(name) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private string TokenSecretName(string backend) => backend switch
    {
        "gitee" => GiteeTokenSecret,
        "gitea" => GiteaTokenSecret,
        "gitlab" => GitLabTokenSecret,
        _ => GistTokenSecret,
    };

    private void RequireSecret(string field, string secretName, string label)
    {
        if (string.IsNullOrEmpty(field) && string.IsNullOrEmpty(ReadVaultSecret(secretName)))
            throw new InvalidOperationException($"请填写 {label}（将写入保险库）。");
        if (!string.IsNullOrEmpty(field) && _vault is not { IsUnlocked: true })
            throw new InvalidOperationException($"请先解锁保险库再保存 {label}。");
    }

    [RelayCommand]
    private void SaveSyncSettings()
    {
        try
        {
            var backend = SelectedSyncBackend?.Value ?? string.Empty;
            if (ReadSyncScopes() == SyncScope.None)
                throw new InvalidOperationException("至少启用一个同步范围。");
            if (!string.IsNullOrEmpty(SyncEncryptionPassword) && _vault is not { IsUnlocked: true })
                throw new InvalidOperationException("请先解锁保险库再保存同步加密密码。");
            switch (backend)
            {
                case "webdav":
                    if (!Uri.TryCreate(SyncWebDavUrl.Trim(), UriKind.Absolute, out var webdavUri) || webdavUri.Scheme is not ("http" or "https"))
                        throw new InvalidOperationException("WebDAV 地址必须是 http(s) 绝对地址。");
                    if (webdavUri.Scheme == "http" && !SyncWebDavAllowInsecure)
                        throw new InvalidOperationException("WebDAV 默认要求 HTTPS；如使用局域网 HTTP 请勾选允许不安全 HTTP。");
                    if (string.IsNullOrWhiteSpace(SyncWebDavPath) || SyncWebDavPath.Contains("..", StringComparison.Ordinal))
                        throw new InvalidOperationException("WebDAV 远程路径无效。");
                    if (!string.IsNullOrEmpty(SyncWebDavPassword) && _vault is not { IsUnlocked: true })
                        throw new InvalidOperationException("请先解锁保险库再保存 WebDAV 密码。");
                    _setSetting("sync_webdav_url", SyncWebDavUrl.Trim());
                    _setSetting("sync_webdav_path", SyncWebDavPath.Trim());
                    _setSetting("sync_webdav_username", SyncWebDavUsername.Trim());
                    _setSetting("sync_webdav_allow_insecure", SyncWebDavAllowInsecure);
                    if (!string.IsNullOrEmpty(SyncWebDavPassword)) { _vault!.SetSecret(WebDavPasswordSecret, SyncWebDavPassword); SyncWebDavPassword = string.Empty; }
                    break;
                case "s3":
                    if (!Uri.TryCreate(SyncS3Endpoint.Trim(), UriKind.Absolute, out var s3Uri) || s3Uri.Scheme is not ("http" or "https"))
                        throw new InvalidOperationException("S3 Endpoint 必须是 http(s) 绝对地址。");
                    if (s3Uri.Scheme == "http" && !SyncS3AllowInsecure)
                        throw new InvalidOperationException("S3 默认要求 HTTPS；如使用局域网 HTTP 请勾选允许不安全 HTTP。");
                    if (string.IsNullOrWhiteSpace(SyncS3Bucket) || string.IsNullOrWhiteSpace(SyncS3Key) || string.IsNullOrWhiteSpace(SyncS3AccessKey))
                        throw new InvalidOperationException("请填写 S3 Bucket、Object Key 与 Access Key。");
                    RequireSecret(SyncS3SecretKey, S3SecretSecret, "S3 Secret Key");
                    _setSetting("sync_s3_endpoint", SyncS3Endpoint.Trim());
                    _setSetting("sync_s3_region", string.IsNullOrWhiteSpace(SyncS3Region) ? "us-east-1" : SyncS3Region.Trim());
                    _setSetting("sync_s3_bucket", SyncS3Bucket.Trim());
                    _setSetting("sync_s3_key", SyncS3Key.Trim());
                    _setSetting("sync_s3_access_key", SyncS3AccessKey.Trim());
                    _setSetting("sync_s3_path_style", SyncS3PathStyle);
                    _setSetting("sync_s3_allow_insecure", SyncS3AllowInsecure);
                    if (!string.IsNullOrEmpty(SyncS3SecretKey)) { _vault!.SetSecret(S3SecretSecret, SyncS3SecretKey); SyncS3SecretKey = string.Empty; }
                    break;
                case "gist":
                case "gitee":
                    if (string.IsNullOrWhiteSpace(SyncGistId)) throw new InvalidOperationException("请填写 Gist / 代码片段 ID。");
                    if (string.IsNullOrWhiteSpace(SyncGistFile) || SyncGistFile.IndexOfAny(['/', '\\']) >= 0)
                        throw new InvalidOperationException("Gist 文件名不能包含路径分隔符。");
                    if (!string.IsNullOrWhiteSpace(SyncGistApi))
                    {
                        if (!Uri.TryCreate(SyncGistApi.Trim(), UriKind.Absolute, out var apiUri) || apiUri.Scheme is not ("http" or "https"))
                            throw new InvalidOperationException("Gist API 地址必须是 http(s) 绝对地址。");
                    }
                    RequireSecret(SyncGistToken, TokenSecretName(backend), "Gist Token");
                    _setSetting("sync_gist_id", SyncGistId.Trim());
                    _setSetting("sync_gist_file", SyncGistFile.Trim());
                    _setSetting("sync_gist_api", SyncGistApi.Trim());
                    if (!string.IsNullOrEmpty(SyncGistToken)) { _vault!.SetSecret(TokenSecretName(backend), SyncGistToken); SyncGistToken = string.Empty; }
                    break;
                case "gitea":
                case "gitlab":
                    if (string.IsNullOrWhiteSpace(SyncRepoRepository)) throw new InvalidOperationException("请填写仓库路径（owner/name 或 GitLab 完整路径）。");
                    if (!string.IsNullOrWhiteSpace(SyncRepoServer))
                    {
                        if (!Uri.TryCreate(SyncRepoServer.Trim(), UriKind.Absolute, out var repoUri) || repoUri.Scheme is not ("http" or "https"))
                            throw new InvalidOperationException("仓库服务地址必须是 http(s) 绝对地址。");
                    }
                    if (string.IsNullOrWhiteSpace(SyncRepoBranch) || string.IsNullOrWhiteSpace(SyncRepoPath))
                        throw new InvalidOperationException("请填写分支与仓库文件路径。");
                    RequireSecret(SyncRepoToken, TokenSecretName(backend), "仓库 Token");
                    _setSetting("sync_repo_server", SyncRepoServer.Trim());
                    _setSetting("sync_repo_repository", SyncRepoRepository.Trim());
                    _setSetting("sync_repo_branch", SyncRepoBranch.Trim());
                    _setSetting("sync_repo_path", SyncRepoPath.Trim());
                    if (!string.IsNullOrEmpty(SyncRepoToken)) { _vault!.SetSecret(TokenSecretName(backend), SyncRepoToken); SyncRepoToken = string.Empty; }
                    break;
                case "":
                    break;
                default:
                    throw new InvalidOperationException("该同步后端尚未实现。");
            }
            _setSetting("sync_backend", backend);
            _setSetting("sync_auto", SyncAuto);
            _setSetting("sync_scopes", SyncScopes.Where(item => item.IsEnabled).Select(item => item.Scope.ToString()).ToList());
            if (!string.IsNullOrEmpty(SyncEncryptionPassword))
            {
                _vault!.SetSecret(EncryptionPasswordSecret, SyncEncryptionPassword);
                SyncEncryptionPassword = string.Empty;
            }
            SyncStatusMessage = backend.Length == 0
                ? "同步配置已保存（未配置后端）。"
                : $"同步配置已保存（{SelectedSyncBackend?.Label}）。";
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or SettingException or Attoy.Core.Records.ConfigConflictException or Attoy.Security.VaultException)
        {
            SyncStatusMessage = "保存同步配置失败：" + ex.Message;
        }
    }

    private (ISyncBackend Backend, SyncService Service) CreateSync()
    {
        if (_store is null) throw new InvalidOperationException("数据存储不可用。");
        var backendName = _settings.GetString("sync_backend");
        var encryption = ReadVaultSecret(EncryptionPasswordSecret);
        if (string.IsNullOrEmpty(encryption)) throw new InvalidOperationException("请先设置同步加密密码并保存配置。");
        ISyncBackend backend;
        switch (backendName)
        {
            case "webdav":
            {
                var url = _settings.GetString("sync_webdav_url");
                if (string.IsNullOrWhiteSpace(url)) throw new InvalidOperationException("请先配置 WebDAV 地址。");
                backend = new WebDavSyncBackend(new WebDavSyncOptions
                {
                    BaseUri = new Uri(url),
                    RemotePath = _settings.GetString("sync_webdav_path"),
                    Username = _settings.GetString("sync_webdav_username"),
                    Password = ReadVaultSecret(WebDavPasswordSecret),
                    AllowInsecureHttp = _settings.GetBool("sync_webdav_allow_insecure"),
                });
                break;
            }
            case "s3":
            {
                var endpoint = _settings.GetString("sync_s3_endpoint");
                if (string.IsNullOrWhiteSpace(endpoint)) throw new InvalidOperationException("请先配置 S3 Endpoint。");
                var secret = ReadVaultSecret(S3SecretSecret);
                if (string.IsNullOrEmpty(secret)) throw new InvalidOperationException("请先设置 S3 Secret Key 并保存配置。");
                backend = new S3SyncBackend(new S3SyncOptions
                {
                    Endpoint = new Uri(endpoint),
                    Region = _settings.GetString("sync_s3_region"),
                    Bucket = _settings.GetString("sync_s3_bucket"),
                    Key = _settings.GetString("sync_s3_key"),
                    AccessKey = _settings.GetString("sync_s3_access_key"),
                    SecretKey = secret,
                    PathStyle = _settings.GetBool("sync_s3_path_style"),
                    AllowInsecureHttp = _settings.GetBool("sync_s3_allow_insecure"),
                });
                break;
            }
            case "gist":
            case "gitee":
            {
                var token = ReadVaultSecret(TokenSecretName(backendName));
                if (string.IsNullOrEmpty(token)) throw new InvalidOperationException("请先设置 Gist Token 并保存配置。");
                var api = _settings.GetString("sync_gist_api");
                backend = new GistSyncBackend(new GistSyncOptions
                {
                    Provider = backendName == "gitee" ? GistProvider.Gitee : GistProvider.GitHub,
                    ApiBase = string.IsNullOrWhiteSpace(api) ? null : new Uri(api),
                    GistId = _settings.GetString("sync_gist_id"),
                    FileName = _settings.GetString("sync_gist_file"),
                    Token = token,
                });
                break;
            }
            case "gitea":
            case "gitlab":
            {
                var token = ReadVaultSecret(TokenSecretName(backendName));
                if (string.IsNullOrEmpty(token)) throw new InvalidOperationException("请先设置仓库 Token 并保存配置。");
                var server = _settings.GetString("sync_repo_server");
                backend = new RepoFileSyncBackend(new RepoFileSyncOptions
                {
                    Provider = backendName == "gitlab" ? RepoFileProvider.GitLab : RepoFileProvider.Gitea,
                    Server = string.IsNullOrWhiteSpace(server) ? null : new Uri(server),
                    Repository = _settings.GetString("sync_repo_repository"),
                    Branch = _settings.GetString("sync_repo_branch"),
                    Path = _settings.GetString("sync_repo_path"),
                    Token = token,
                });
                break;
            }
            default:
                throw new InvalidOperationException("请先选择并保存同步后端。");
        }
        var scopes = ReadSyncScopes();
        if (scopes == SyncScope.None) scopes = SyncScope.All;
        return (backend, new SyncService(_store, backend, encryption, new SyncOptions { Scopes = scopes }));
    }

    [RelayCommand]
    private async Task TestSyncAsync()
    {
        try
        {
            var (backend, _) = CreateSync();
            try
            {
                SyncStatusMessage = backend is ISyncConnectableBackend connectable
                    ? await connectable.TestAsync()
                    : "该后端不支持连接测试。";
            }
            finally
            {
                if (backend is IDisposable disposable) disposable.Dispose();
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or SyncBackendException or HttpRequestException or TaskCanceledException)
        {
            var kind = SyncFailureClassifier.Classify(ex);
            SyncStatusMessage = $"连接测试失败[{SyncFailureClassifier.Describe(kind)}]：{ex.Message}";
        }
    }

    [RelayCommand]
    private Task SyncNow() => SyncNowAsync();

    public async Task SyncNowAsync(bool silent = false)
    {
        SyncLock? syncLock = null;
        try
        {
            if (!string.IsNullOrEmpty(DataDirectory))
                syncLock = SyncLock.TryAcquire(Path.Combine(DataDirectory, "sync.lock"));
            var (backend, service) = CreateSync();
            try
            {
                if (!silent) SyncStatusMessage = "正在同步…";
                var result = await service.SyncAsync();
                if (result.Success)
                {
                    SyncStatusMessage = $"同步完成：拉取 {result.Pulled} 条，应用 {result.Applied} 条，推送 {result.Pushed} 条。";
                    SyncCompleted?.Invoke();
                }
                else
                {
                    var kind = SyncFailureClassifier.Classify(result.Error);
                    SyncStatusMessage = $"同步失败[{SyncFailureClassifier.Describe(kind)}]：{result.Error}";
                }
            }
            finally
            {
                if (backend is IDisposable disposable) disposable.Dispose();
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or BackupException or SyncBackendException or HttpRequestException or TaskCanceledException or IOException or SyncBusyException)
        {
            var kind = SyncFailureClassifier.Classify(ex);
            if (!silent) SyncStatusMessage = $"同步失败[{SyncFailureClassifier.Describe(kind)}]：{ex.Message}";
        }
        finally
        {
            syncLock?.Dispose();
        }
    }

    public void ExportBackup(string path, string password)
    {
        if (_store is null) { BackupStatusMessage = "数据存储不可用。"; return; }
        try
        {
            var options = new BackupOptions
            {
                KnownHostsPath = string.IsNullOrEmpty(DataDirectory) ? null : Path.Combine(DataDirectory, "known_hosts"),
                SchemesDirectory = string.IsNullOrEmpty(DataDirectory) ? null : Path.Combine(DataDirectory, "schemes"),
            };
            BackupService.ExportToFile(_store, path, password, options);
            BackupStatusMessage = $"已导出加密备份：{Path.GetFileName(path)}";
        }
        catch (Exception ex) when (ex is BackupException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            BackupStatusMessage = "导出备份失败：" + ex.Message;
        }
    }

    public void ImportBackup(string path, string password)
    {
        if (_store is null) { BackupStatusMessage = "数据存储不可用。"; return; }
        try
        {
            var options = new BackupRestoreOptions
            {
                KnownHostsPath = string.IsNullOrEmpty(DataDirectory) ? null : Path.Combine(DataDirectory, "known_hosts"),
                SchemesDirectory = string.IsNullOrEmpty(DataDirectory) ? null : Path.Combine(DataDirectory, "schemes"),
            };
            var result = BackupService.ImportFromFile(_store, path, password, options);
            BackupStatusMessage = $"已导入备份：恢复 {result.Applied} 条记录、{result.FilesRestored} 个文件（已保留 .before-restore 副本）。";
            _refreshFromSettings();
            BackupImported?.Invoke();
        }
        catch (Exception ex) when (ex is BackupException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            BackupStatusMessage = "导入备份失败：" + ex.Message;
        }
    }

    public void ImportMottyData(string mottyDataDirectory)
    {
        if (_store is null) { BackupStatusMessage = "数据存储不可用。"; return; }
        try
        {
            var result = MottyDataImporter.Import(_store, mottyDataDirectory, new MottyImportOptions
            {
                KnownHostsPath = string.IsNullOrEmpty(DataDirectory) ? null : Path.Combine(DataDirectory, "known_hosts"),
                SchemesDirectory = string.IsNullOrEmpty(DataDirectory) ? null : Path.Combine(DataDirectory, "schemes"),
            });
            BackupStatusMessage = $"已从 Motty 导入：主机 {result.ImportedHosts}、快捷命令 {result.ImportedSnippets}、高亮规则 {result.ImportedHighlights}、跳过 {result.Skipped}、文件 {result.FilesRestored}。";
            if (result.Preview.Warnings.Count > 0)
                BackupStatusMessage += " " + string.Join(" ", result.Preview.Warnings.Take(2));
            _refreshFromSettings();
            BackupImported?.Invoke();
        }
        catch (Exception ex) when (ex is MottyImportException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            BackupStatusMessage = "导入 Motty 数据失败：" + ex.Message;
        }
    }
}
