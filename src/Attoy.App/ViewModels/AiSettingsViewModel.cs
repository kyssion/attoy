using System.Collections.ObjectModel;
using Attoy.Ai;
using Attoy.App.Services;
using Attoy.Core.Settings;
using CommunityToolkit.Mvvm.Input;

namespace Attoy.App.ViewModels;

/// <summary>Dedicated settings category view-model for AI providers, local CLI adapters and lifecycle hooks.</summary>
public sealed partial class AiSettingsViewModel : CommunityToolkit.Mvvm.ComponentModel.ObservableObject
{
    private readonly Attoy.Core.Settings.SettingsService _settings;
    private readonly Attoy.Security.VaultStore? _vault;
    private readonly AiProviderCatalog? _aiProviders;
    private readonly IAiProviderClient? _aiClient;
    private readonly Action<string, object> _setSetting;
    private readonly Action<string> _setStatus;
    private bool _loading;
    private readonly Dictionary<string, AiCliAuthResult> _aiCliAuthResults = new(StringComparer.Ordinal);

    public AiSettingsViewModel(
        Attoy.Core.Settings.SettingsService settings,
        Attoy.Security.VaultStore? vault,
        AiProviderCatalog? aiProviders,
        IAiProviderClient? aiClient,
        IReadOnlyList<AiProviderKindOption> providerKindOptions,
        IReadOnlyList<AiReasoningOption> reasoningOptions,
        Action<string, object> setSetting,
        Action<string> setStatus)
    {
        _settings = settings;
        _vault = vault;
        _aiProviders = aiProviders;
        _aiClient = aiClient;
        AiProviderKindOptions = providerKindOptions;
        AiReasoningOptions = reasoningOptions;
        _setSetting = setSetting;
        _setStatus = setStatus;
        _selectedAiProviderKind = AiProviderKindOptions[0];
        _selectedAiReasoningEffort = AiReasoningOptions[0];
    }

    public ObservableCollection<AiProviderItem> AiProviders { get; } = [];
    public ObservableCollection<AiCliAdapterOption> AiCliAdapterOptions { get; } = [];
    public ObservableCollection<AiCliAdapterStatusItem> DetectedCliAdapters { get; } = [];
    public IReadOnlyList<AiProviderKindOption> AiProviderKindOptions { get; }
    public IReadOnlyList<AiReasoningOption> AiReasoningOptions { get; }
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private AiProviderItem? _selectedAiProvider;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string _aiProviderName = string.Empty;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private AiProviderKindOption _selectedAiProviderKind = null!;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private AiReasoningOption _selectedAiReasoningEffort = null!;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private AiCliAdapterOption? _selectedAiCliAdapter;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string _aiCliPath = string.Empty;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string _aiCliStatusMessage = string.Empty;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string _aiProviderEndpoint = "https://api.openai.com/v1";
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string _aiProviderModel = string.Empty;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string _aiProviderApiKey = string.Empty;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string _aiProviderStatusMessage = string.Empty;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string _aiProviderModelsStatus = string.Empty;
    public ObservableCollection<string> AiModels { get; } = [];
    public bool HasAiProviderStatus => !string.IsNullOrWhiteSpace(AiProviderStatusMessage);
    public bool HasAiProviderModelsStatus => !string.IsNullOrWhiteSpace(AiProviderModelsStatus);
    partial void OnAiProviderModelsStatusChanged(string value) => OnPropertyChanged(nameof(HasAiProviderModelsStatus));
    public event Action<string, string>? OpenCliLoginRequested;

    public IReadOnlyList<AiProviderPreset> AiProviderPresets => Attoy.Ai.AiProviderPresets.All;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private AiProviderPreset? _selectedAiPreset;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string _aiTransferRoot = string.Empty;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string _aiCustomInstructions = string.Empty;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string _aiInstructionsStatusMessage = string.Empty;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string _aiMaxHostsText = "7";
    public bool IsAiCliKindSelected => SelectedAiProviderKind.Value == AiProviderKind.LocalCli;
    public bool IsHttpAiProviderSelected => !IsAiCliKindSelected;
    public bool HasAiCliStatus => !string.IsNullOrWhiteSpace(AiCliStatusMessage);
    public bool HasAiInstructionsStatus => !string.IsNullOrWhiteSpace(AiInstructionsStatusMessage);
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string _aiHooksText = "[]";
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string _aiHooksStatusMessage = string.Empty;
    public bool HasAiHooksStatus => !string.IsNullOrWhiteSpace(AiHooksStatusMessage);
    partial void OnAiHooksStatusMessageChanged(string value) => OnPropertyChanged(nameof(HasAiHooksStatus));

    [RelayCommand]
    public void SaveAiHooks()
    {
        var parsed = AiHookDispatcher.Parse(AiHooksText, out var error);
        if (error.Length > 0) { AiHooksStatusMessage = error; return; }
        try
        {
            var normalized = AiHookDispatcher.Format(parsed);
            _setSetting("ai_lifecycle_hooks", normalized);
            AiHooksText = normalized;
            AiHooksStatusMessage = parsed.Count == 0 ? Localization.TCurrent("settings.ai_hooks_cleared", "已清空 AI lifecycle hooks。") : Localization.FormatCurrent("settings.ai_hooks_saved_count_format", "已保存 {0} 个 AI lifecycle hooks（仅本机）。", parsed.Count);
        }
        catch (Exception ex) when (ex is SettingException or Attoy.Core.Records.ConfigConflictException)
        {
            AiHooksStatusMessage = Localization.FormatCurrent("settings.ai_hooks_save_failed_format", "保存 hooks 失败：{0}", ex.Message);
        }
    }

    partial void OnAiCliStatusMessageChanged(string value) => OnPropertyChanged(nameof(HasAiCliStatus));
    partial void OnAiInstructionsStatusMessageChanged(string value) => OnPropertyChanged(nameof(HasAiInstructionsStatus));

    partial void OnAiMaxHostsTextChanged(string value)
    {
        if (_loading) return;
        if (!int.TryParse(value, out var count) || count is < 1 or > 64)
        {
            AiInstructionsStatusMessage = "主机数量上限必须在 1–64 之间。";
            return;
        }
        try
        {
            _setSetting("ai_max_hosts", count);
            AiInstructionsStatusMessage = $"已保存 AI 主机/终端上下文上限：{count}。";
        }
        catch (Exception ex) when (ex is Attoy.Core.Settings.SettingException or Attoy.Core.Records.ConfigConflictException)
        {
            AiInstructionsStatusMessage = "保存主机上限失败：" + ex.Message;
        }
    }

    public void InitializeTransfer()
    {
        _loading = true;
        try
        {
            AiTransferRoot = _settings.GetString("ai_transfer_root");
            AiCustomInstructions = _settings.GetString("ai_custom_instructions");
            AiMaxHostsText = _settings.GetInt("ai_max_hosts").ToString();
            AiInstructionsStatusMessage = string.Empty;
        }
        catch (Exception)
        {
            AiTransferRoot = string.Empty;
            AiCustomInstructions = string.Empty;
        }
        finally { _loading = false; }
    }

    public void RefreshSettings()
    {
        _loading = true;
        try
        {
            AiTransferRoot = _settings.GetString("ai_transfer_root");
            AiCustomInstructions = _settings.GetString("ai_custom_instructions");
            AiMaxHostsText = _settings.GetInt("ai_max_hosts").ToString();
            AiHooksText = _settings.GetString("ai_lifecycle_hooks");
        }
        catch (Exception)
        {
            AiTransferRoot = string.Empty;
            AiCustomInstructions = string.Empty;
            AiHooksText = "[]";
        }
        finally { _loading = false; }
    }

    partial void OnAiTransferRootChanged(string value)
    {
        if (_loading) return;
        _setSetting("ai_transfer_root", (value ?? string.Empty).Trim()); _setStatus("已保存 AI 本机传输根目录。");
    }

    partial void OnAiCustomInstructionsChanged(string value)
    {
        if (_loading) return;
        var raw = value ?? string.Empty;
        if (raw.Length > 256)
        {
            AiInstructionsStatusMessage = "自定义指令最多 256 个字符。";
            return;
        }
        if (raw.Any(char.IsControl))
        {
            AiInstructionsStatusMessage = "自定义指令不能包含控制字符。";
            return;
        }
        try
        {
            var trimmed = raw.Trim();
            _setSetting("ai_custom_instructions", trimmed);
            AiInstructionsStatusMessage = trimmed.Length == 0 ? "已清空 AI 自定义指令。" : "已保存 AI 自定义指令（仅本机保存）。";
        }
        catch (Exception ex) when (ex is Attoy.Core.Settings.SettingException or Attoy.Core.Records.ConfigConflictException)
        {
            AiInstructionsStatusMessage = "保存 AI 自定义指令失败：" + ex.Message;
        }
    }

    public void InitializeCliAdapters()
    {
        _loading = true;
        try
        {
            AiCliAdapterOptions.Clear();
            foreach (var adapter in Attoy.Ai.AiCliAdapters.All)
                AiCliAdapterOptions.Add(new AiCliAdapterOption(adapter.Id, adapter.Name, adapter.Program, adapter.Description));
            RefreshAiCliItems();
            SelectedAiCliAdapter = AiCliAdapterOptions.FirstOrDefault();
            UpdateAiCliSelectionStatus();
        }
        finally
        {
            _loading = false;
        }
    }

    private void RefreshAiCliItems()
    {
        DetectedCliAdapters.Clear();
        foreach (var adapter in Attoy.Ai.AiCliAdapters.All)
        {
            var discovery = AiCliDiscovery.Discover(adapter.Id);
            var auth = _aiCliAuthResults.TryGetValue(adapter.Id, out var result) ? AuthSummary(result.State) : "未检查";
            DetectedCliAdapters.Add(new AiCliAdapterStatusItem(
                adapter.Id, adapter.Name, adapter.Program, discovery.ExecutablePath, discovery.Installed, auth));
        }
    }

    private static string AuthSummary(AiCliAuthState state) => state switch
    {
        AiCliAuthState.Configured => "已登录",
        AiCliAuthState.SignedOut => "未登录",
        AiCliAuthState.Failed => "检查失败",
        _ => "未知/未检查",
    };

    private void UpdateAiCliSelectionStatus()
    {
        if (SelectedAiCliAdapter is not { } adapter)
        {
            AiCliStatusMessage = "请选择本机 CLI 适配器。";
            return;
        }
        AiCliDiscoveryResult discovery;
        try { discovery = AiCliDiscovery.Discover(adapter.Id, AiCliPath); }
        catch (Exception ex)
        {
            AiCliStatusMessage = "检测本机 CLI 失败：" + ex.Message;
            return;
        }
        var auth = _aiCliAuthResults.TryGetValue(adapter.Id, out var result) ? result.Message : "尚未检查登录状态。";
        AiCliStatusMessage = discovery.Installed
            ? $"{adapter.Name}：已发现 {discovery.ExecutablePath}；认证：{auth}"
            : $"{adapter.Name}：{discovery.Message} 认证：{auth}";
    }

    partial void OnSelectedAiProviderKindChanged(AiProviderKindOption value)
    {
        OnPropertyChanged(nameof(IsAiCliKindSelected));
        OnPropertyChanged(nameof(IsHttpAiProviderSelected));
        if (!_loading) UpdateAiCliSelectionStatus();
    }

    partial void OnSelectedAiCliAdapterChanged(AiCliAdapterOption? value)
    {
        if (_loading) return;
        UpdateAiCliSelectionStatus();
    }

    partial void OnAiCliPathChanged(string value)
    {
        if (_loading) return;
        UpdateAiCliSelectionStatus();
    }

    [RelayCommand]
    private void RefreshAiCliDiscovery()
    {
        RefreshAiCliItems();
        UpdateAiCliSelectionStatus();
        AiCliStatusMessage = "已刷新本机 CLI 检测。" + AiCliStatusMessage;
    }

    [RelayCommand]
    private async Task CheckAiCliAuthAsync()
    {
        if (SelectedAiCliAdapter is not { } adapter)
        {
            AiCliStatusMessage = "请选择要检查认证状态的本机 CLI。";
            return;
        }
        var id = adapter.Id;
        var path = AiCliPath;
        AiCliStatusMessage = $"正在检查 {adapter.Name} 的登录状态…";
        var result = await CheckCliAuthCoreAsync(id, path);
        AiCliStatusMessage = $"{adapter.Name}：{result.Message}";
    }

    public async Task<AiCliAuthResult> RefreshCliAuthAsync(string adapterId, string? executablePath = null, TimeSpan? timeout = null)
    {
        var adapter = Attoy.Ai.AiCliAdapters.Find(adapterId);
        var result = await CheckCliAuthCoreAsync(adapterId, executablePath, timeout);
        if (adapter is not null) AiCliStatusMessage = $"{adapter.Name}：{result.Message}";
        return result;
    }

    private async Task<AiCliAuthResult> CheckCliAuthCoreAsync(string adapterId, string? executablePath, TimeSpan? timeout = null)
    {
        var result = await AiCliAuthChecker.CheckAsync(adapterId, executablePath, timeout ?? TimeSpan.FromSeconds(5));
        _aiCliAuthResults[adapterId] = result;
        RefreshAiCliItems();
        UpdateAiCliSelectionStatus();
        return result;
    }

    [RelayCommand]
    private void OpenAiCliLoginTerminal()
    {
        if (SelectedAiCliAdapter is not { } adapter)
        {
            AiCliStatusMessage = "请选择要登录的本机 CLI。";
            return;
        }
        var discovery = AiCliDiscovery.Discover(adapter.Id, AiCliPath);
        if (!discovery.Installed)
        {
            AiCliStatusMessage = $"{adapter.Name}：{discovery.Message}";
            return;
        }
        var preset = Attoy.Ai.AiCliAdapters.Find(adapter.Id);
        AiCliStatusMessage = preset?.LoginClearsCredentials == true
            ? $"{adapter.Name}：登录前将确认（该登录会清除已有凭据）；登录终端不记录日志/AI上下文/录制/会话恢复。"
            : $"{adapter.Name}：正在打开敏感登录终端；该终端不记录日志/AI上下文/录制/会话恢复。";
        OpenCliLoginRequested?.Invoke(adapter.Id, discovery.ExecutablePath);
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void ApplyAiPreset()
    {
        if (SelectedAiPreset is not { } preset)
        {
            AiProviderStatusMessage = "请选择预设服务商。";
            return;
        }
        AiProviderName = preset.Name;
        SelectedAiProviderKind = AiProviderKindOptions.FirstOrDefault(o => o.Value == preset.Kind) ?? AiProviderKindOptions[0];
        AiProviderEndpoint = preset.Endpoint;
        AiProviderModel = preset.SuggestedModel;
        AiProviderApiKey = string.Empty;
        SelectedAiReasoningEffort = AiReasoningOptions[0];
        AiProviderStatusMessage = "已应用预设：" + preset.Name + "（API Key 仍需填写并写入保险库）。";
    }

    public void RefreshAiProviders()
    {
        AiProviders.Clear();
        if (_aiProviders is null) return;
        try
        {
            foreach (var provider in _aiProviders.List()) AiProviders.Add(new AiProviderItem(provider));
        }
        catch (Exception ex) { AiProviderStatusMessage = "读取 AI 服务商失败：" + ex.Message; }
    }

    partial void OnSelectedAiProviderChanged(AiProviderItem? value)
    {
        if (value is null) return;
        _loading = true;
        AiProviderName = value.Provider.Name;
        SelectedAiProviderKind = AiProviderKindOptions.FirstOrDefault(o => o.Value == value.Provider.Kind) ?? AiProviderKindOptions[0];
        AiProviderEndpoint = value.Provider.Endpoint;
        AiProviderModel = value.Provider.Model;
        AiProviderApiKey = string.Empty;
        SelectedAiReasoningEffort = AiReasoningOptions.FirstOrDefault(
            o => string.Equals(o.Value, AiReasoningLevels.Normalize(value.Provider.ReasoningEffort) ?? string.Empty, StringComparison.Ordinal))
            ?? AiReasoningOptions[0];
        SelectedAiCliAdapter = value.Provider.Kind == AiProviderKind.LocalCli
            ? AiCliAdapterOptions.FirstOrDefault(o => o.Id == value.Provider.CliAdapterId) ?? AiCliAdapterOptions.FirstOrDefault()
            : AiCliAdapterOptions.FirstOrDefault();
        AiCliPath = value.Provider.Kind == AiProviderKind.LocalCli ? value.Provider.CliPath : string.Empty;
        AiModels.Clear();
        AiProviderModelsStatus = string.Empty;
        _loading = false;
        UpdateAiCliSelectionStatus();
    }

    [RelayCommand]
    private void UpdateAiProvider()
    {
        if (_aiProviders is null || SelectedAiProvider is null)
        {
            AiProviderStatusMessage = "请选择要更新的 AI 服务商。";
            return;
        }
        var id = SelectedAiProvider.Id;
        var existing = _aiProviders.Get(id);
        var revision = _aiProviders.GetRevision(id);
        if (existing is null || revision is null)
        {
            AiProviderStatusMessage = "AI 服务商不存在或已被删除。";
            return;
        }
        var isCli = SelectedAiProviderKind.Value == AiProviderKind.LocalCli;
        if (isCli && SelectedAiCliAdapter is null)
        {
            AiProviderStatusMessage = "请选择本机 CLI 适配器。";
            return;
        }
        if (!isCli && !string.IsNullOrEmpty(AiProviderApiKey) && _vault is not { IsUnlocked: true })
        {
            AiProviderStatusMessage = "保险库未解锁，无法保存 API Key；请先解锁保险库或留空 Key。";
            return;
        }
        try
        {
            var updated = _aiProviders.Update(existing with
            {
                Name = AiProviderName,
                Kind = SelectedAiProviderKind.Value,
                Endpoint = isCli ? string.Empty : AiProviderEndpoint,
                Model = isCli && string.IsNullOrWhiteSpace(AiProviderModel) ? "default" : AiProviderModel,
                CliAdapterId = isCli ? SelectedAiCliAdapter!.Id : string.Empty,
                CliPath = isCli ? AiCliPath : string.Empty,
                ReasoningEffort = SelectedAiReasoningEffort.Value,
            }, revision);
            if (isCli)
            {
                if (_vault is { IsUnlocked: true } && !string.IsNullOrEmpty(updated.ApiKeyVaultName))
                {
                    try { _vault.DeleteSecret(updated.ApiKeyVaultName); } catch (Exception) { }
                }
                AiProviderApiKey = string.Empty;
            }
            else if (!string.IsNullOrEmpty(AiProviderApiKey) && _vault is { IsUnlocked: true })
            {
                _vault.SetSecret(updated.ApiKeyVaultName, AiProviderApiKey);
            }
            AiProviderApiKey = string.Empty;
            RefreshAiProviders();
            SelectedAiProvider = AiProviders.FirstOrDefault(p => p.Id == updated.Id);
            AiProviderStatusMessage = "已更新 AI 服务商：" + updated.Name;
        }
        catch (AiProviderValidationException ex) { AiProviderStatusMessage = string.Join("；", ex.Errors); }
        catch (Exception ex) when (ex is Attoy.Security.VaultException or Attoy.Core.Records.ConfigStoreException or Attoy.Core.Records.ConfigConflictException)
        {
            AiProviderStatusMessage = "更新失败：" + ex.Message;
        }
    }

    [RelayCommand]
    private async Task RefreshAiModelsAsync()
    {
        if (SelectedAiProviderKind.Value == AiProviderKind.LocalCli)
        {
            var adapterId = SelectedAiCliAdapter?.Id ?? string.Empty;
            IReadOnlyList<string> models;
            string message;
            var path = AiCliPath;
            if (string.IsNullOrWhiteSpace(path))
            {
                try { path = AiCliDiscovery.Discover(adapterId, path).ExecutablePath; }
                catch (Exception) { path = string.Empty; }
            }
            if (!string.IsNullOrWhiteSpace(path))
            {
                var result = await AiCliModelService.DiscoverAsync(adapterId, path);
                models = result.Models;
                message = result.Message;
            }
            else
            {
                models = AiCliModelCatalog.KnownModels(adapterId);
                message = "未发现本机 CLI，使用推荐模型列表。";
            }
            AiModels.Clear();
            foreach (var model in models) AiModels.Add(model);
            if (!string.IsNullOrWhiteSpace(AiProviderModel) && !AiModels.Contains(AiProviderModel, StringComparer.OrdinalIgnoreCase))
                AiModels.Add(AiProviderModel);
            if (string.IsNullOrWhiteSpace(AiProviderModel) && AiModels.Count > 0)
                AiProviderModel = AiModels[0];
            AiProviderModelsStatus = $"本机 CLI：{message}";
            return;
        }
        if (_aiClient is null) { AiProviderModelsStatus = "AI 客户端不可用。"; return; }
        var endpoint = AiProviderEndpoint?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(endpoint) || !Uri.TryCreate(endpoint, UriKind.Absolute, out _))
        {
            AiProviderModelsStatus = "请先填写有效的 Endpoint。";
            return;
        }
        var apiKey = AiProviderApiKey;
        if (string.IsNullOrWhiteSpace(apiKey) && SelectedAiProvider is not null && _vault is { IsUnlocked: true })
        {
            try { apiKey = _vault.GetSecret(SelectedAiProvider.Provider.ApiKeyVaultName); }
            catch (Exception) { }
        }
        var provider = new AiProvider
        {
            Id = SelectedAiProvider?.Id ?? string.Empty,
            Name = string.IsNullOrWhiteSpace(AiProviderName) ? "model-refresh" : AiProviderName,
            Kind = SelectedAiProviderKind.Value,
            Endpoint = endpoint,
            Model = string.IsNullOrWhiteSpace(AiProviderModel) ? "pending" : AiProviderModel,
        };
        AiProviderModelsStatus = "正在获取模型列表…";
        try
        {
            var models = await _aiClient.ListModelsAsync(provider, string.IsNullOrWhiteSpace(apiKey) ? null : apiKey);
            AiModels.Clear();
            foreach (var model in models) AiModels.Add(model);
            if (!string.IsNullOrWhiteSpace(AiProviderModel) && !AiModels.Contains(AiProviderModel))
                AiModels.Add(AiProviderModel);
            if (string.IsNullOrWhiteSpace(AiProviderModel) && AiModels.Count > 0)
                AiProviderModel = AiModels[0];
            AiProviderModelsStatus = $"已获取 {models.Count} 个模型。";
        }
        catch (OperationCanceledException)
        {
            AiProviderModelsStatus = "获取模型列表已取消。";
        }
        catch (Exception ex) when (ex is AiProviderException or HttpRequestException or TaskCanceledException or NotSupportedException or IOException)
        {
            AiProviderModelsStatus = "获取模型失败：" + (ex is TaskCanceledException ? "请求超时" : ex.Message);
        }
    }

    [RelayCommand]
    private void AddAiProvider()
    {
        if (_aiProviders is null) { AiProviderStatusMessage = "AI 服务商目录不可用。"; return; }
        if (SelectedAiProvider is not null)
        {
            AiProviderStatusMessage = "请先取消选择或点击「新建」再添加。";
            return;
        }
        var isCli = SelectedAiProviderKind.Value == AiProviderKind.LocalCli;
        if (isCli && SelectedAiCliAdapter is null)
        {
            AiProviderStatusMessage = "请选择本机 CLI 适配器。";
            return;
        }
        try
        {
            var provider = _aiProviders.Add(new AiProvider
            {
                Name = AiProviderName,
                Kind = SelectedAiProviderKind.Value,
                Endpoint = isCli ? string.Empty : AiProviderEndpoint,
                Model = isCli && string.IsNullOrWhiteSpace(AiProviderModel) ? "default" : AiProviderModel,
                CliAdapterId = isCli ? SelectedAiCliAdapter!.Id : string.Empty,
                CliPath = isCli ? AiCliPath : string.Empty,
                ReasoningEffort = SelectedAiReasoningEffort.Value,
            });
            if (!isCli && !string.IsNullOrEmpty(AiProviderApiKey))
            {
                if (_vault is not { IsUnlocked: true })
                {
                    _aiProviders.Delete(provider.Id);
                    AiProviderStatusMessage = "保险库未解锁，无法保存 API Key；请先解锁保险库或留空 Key。";
                    return;
                }
                _vault.SetSecret(provider.ApiKeyVaultName, AiProviderApiKey);
            }
            AiProviderName = string.Empty;
            AiProviderModel = string.Empty;
            AiProviderApiKey = string.Empty;
            SelectedAiProvider = null;
            RefreshAiProviders();
            AiProviderStatusMessage = "已添加 AI 服务商：" + provider.Name;
        }
        catch (AiProviderValidationException ex) { AiProviderStatusMessage = string.Join("；", ex.Errors); }
        catch (Exception ex) when (ex is Attoy.Security.VaultException or Attoy.Core.Records.ConfigStoreException)
        {
            AiProviderStatusMessage = "添加失败：" + ex.Message;
        }
    }

    [RelayCommand]
    private void DeleteAiProvider()
    {
        if (_aiProviders is null || SelectedAiProvider is null) { AiProviderStatusMessage = "请选择要删除的 AI 服务商。"; return; }
        try
        {
            var id = SelectedAiProvider.Id;
            var vaultName = SelectedAiProvider.Provider.ApiKeyVaultName;
            _aiProviders.Delete(id);
            try { if (_vault is { IsUnlocked: true } && !string.IsNullOrEmpty(vaultName)) _vault.DeleteSecret(vaultName); } catch (Exception) { }
            SelectedAiProvider = null;
            RefreshAiProviders();
            AiProviderStatusMessage = "AI 服务商已删除。";
        }
        catch (Exception ex) when (ex is Attoy.Core.Records.ConfigStoreException or Attoy.Core.Records.ConfigConflictException)
        {
            AiProviderStatusMessage = "删除失败：" + ex.Message;
        }
    }

    [RelayCommand]
    private void NewAiProvider()
    {
        SelectedAiProvider = null;
        AiProviderName = string.Empty;
        AiProviderModel = string.Empty;
        AiProviderApiKey = string.Empty;
        AiProviderStatusMessage = string.Empty;
        SelectedAiReasoningEffort = AiReasoningOptions[0];
        AiCliPath = string.Empty;
        UpdateAiCliSelectionStatus();
    }
}
