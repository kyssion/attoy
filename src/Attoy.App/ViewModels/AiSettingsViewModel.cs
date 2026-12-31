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
    public IReadOnlyList<AiProviderKindOption> AiProviderKindOptions { get; private set; }
    public IReadOnlyList<AiReasoningOption> AiReasoningOptions { get; private set; }

    public void NotifyLocalizationChanged()
    {
        var kind = SelectedAiProviderKind?.Value;
        var reasoning = SelectedAiReasoningEffort?.Value;
        var providerId = SelectedAiProvider?.Id;
        var adapterId = SelectedAiCliAdapter?.Id;
        var defaults = SettingsOptionCatalog.Create();
        _loading = true;
        try
        {
            AiProviderKindOptions = defaults.AiProviderKindOptions;
            AiReasoningOptions = defaults.AiReasoningOptions;
            OnPropertyChanged(nameof(AiProviderKindOptions));
            OnPropertyChanged(nameof(AiReasoningOptions));
            SelectedAiProviderKind = AiProviderKindOptions.FirstOrDefault(o => o.Value == kind) ?? AiProviderKindOptions[0];
            SelectedAiReasoningEffort = AiReasoningOptions.FirstOrDefault(o => o.Value == reasoning) ?? AiReasoningOptions[0];
            AiCliAdapterOptions.Clear();
            foreach (var adapter in Attoy.Ai.AiCliAdapters.All)
                AiCliAdapterOptions.Add(new AiCliAdapterOption(adapter.Id, adapter.Name, adapter.Program, adapter.Description));
            RefreshAiCliItems();
            SelectedAiCliAdapter = AiCliAdapterOptions.FirstOrDefault(o => o.Id == adapterId) ?? AiCliAdapterOptions.FirstOrDefault();
            RefreshAiProviders();
            SelectedAiProvider = AiProviders.FirstOrDefault(p => p.Id == providerId);
            UpdateAiCliSelectionStatus();
        }
        finally { _loading = false; }
    }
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
            AiHooksStatusMessage = parsed.Count == 0 ? Localization.TCurrent("settings.ai_hooks_cleared") : Localization.FormatCurrent("settings.ai_hooks_saved_count_format", parsed.Count);
        }
        catch (Exception ex) when (ex is SettingException or Attoy.Core.Records.ConfigConflictException)
        {
            AiHooksStatusMessage = Localization.FormatCurrent("settings.ai_hooks_save_failed_format", ex.Message);
        }
    }

    partial void OnAiCliStatusMessageChanged(string value) => OnPropertyChanged(nameof(HasAiCliStatus));
    partial void OnAiInstructionsStatusMessageChanged(string value) => OnPropertyChanged(nameof(HasAiInstructionsStatus));

    partial void OnAiMaxHostsTextChanged(string value)
    {
        if (_loading) return;
        if (!int.TryParse(value, out var count) || count is < 1 or > 64)
        {
            AiInstructionsStatusMessage = Localization.TCurrent("i18n.settings_vm.ai_max_hosts_invalid");
            return;
        }
        try
        {
            _setSetting("ai_max_hosts", count);
            AiInstructionsStatusMessage = Localization.FormatCurrent("i18n.settings_vm.ai_max_hosts_saved_format", count);
        }
        catch (Exception ex) when (ex is Attoy.Core.Settings.SettingException or Attoy.Core.Records.ConfigConflictException)
        {
            AiInstructionsStatusMessage = Localization.FormatCurrent("i18n.settings_vm.ai_max_hosts_save_failed_format", ex.Message);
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
        _setSetting("ai_transfer_root", (value ?? string.Empty).Trim()); _setStatus(Localization.TCurrent("i18n.settings_vm.ai_transfer_root_saved"));
    }

    partial void OnAiCustomInstructionsChanged(string value)
    {
        if (_loading) return;
        var raw = value ?? string.Empty;
        if (raw.Length > 256)
        {
            AiInstructionsStatusMessage = Localization.TCurrent("i18n.settings_vm.ai_custom_instructions_too_long");
            return;
        }
        if (raw.Any(char.IsControl))
        {
            AiInstructionsStatusMessage = Localization.TCurrent("i18n.settings_vm.ai_custom_instructions_control_chars");
            return;
        }
        try
        {
            var trimmed = raw.Trim();
            _setSetting("ai_custom_instructions", trimmed);
            AiInstructionsStatusMessage = trimmed.Length == 0 ? Localization.TCurrent("i18n.settings_vm.ai_custom_instructions_cleared") : Localization.TCurrent("i18n.settings_vm.ai_custom_instructions_saved");
        }
        catch (Exception ex) when (ex is Attoy.Core.Settings.SettingException or Attoy.Core.Records.ConfigConflictException)
        {
            AiInstructionsStatusMessage = Localization.FormatCurrent("i18n.settings_vm.ai_custom_instructions_save_failed_format", ex.Message);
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
            var auth = _aiCliAuthResults.TryGetValue(adapter.Id, out var result) ? AuthSummary(result.State) : Localization.TCurrent("i18n.settings_vm.ai_cli_auth_unchecked");
            DetectedCliAdapters.Add(new AiCliAdapterStatusItem(
                adapter.Id, adapter.Name, adapter.Program, discovery.ExecutablePath, discovery.Installed, auth));
        }
    }

    private static string AuthSummary(AiCliAuthState state) => state switch
    {
        AiCliAuthState.Configured => Localization.TCurrent("i18n.settings_vm.ai_cli_auth_configured"),
        AiCliAuthState.SignedOut => Localization.TCurrent("i18n.settings_vm.ai_cli_auth_signed_out"),
        AiCliAuthState.Failed => Localization.TCurrent("i18n.settings_vm.ai_cli_auth_failed"),
        _ => Localization.TCurrent("i18n.settings_vm.ai_cli_auth_unknown"),
    };

    private void UpdateAiCliSelectionStatus()
    {
        if (SelectedAiCliAdapter is not { } adapter)
        {
            AiCliStatusMessage = Localization.TCurrent("i18n.settings_vm.ai_cli_select_adapter");
            return;
        }
        AiCliDiscoveryResult discovery;
        try { discovery = AiCliDiscovery.Discover(adapter.Id, AiCliPath); }
        catch (Exception ex)
        {
            AiCliStatusMessage = Localization.FormatCurrent("i18n.settings_vm.ai_cli_discover_failed_format", ex.Message);
            return;
        }
        var auth = _aiCliAuthResults.TryGetValue(adapter.Id, out var result) ? result.Message : Localization.TCurrent("i18n.settings_vm.ai_cli_auth_not_checked");
        AiCliStatusMessage = discovery.Installed
            ? Localization.FormatCurrent("i18n.settings_vm.ai_cli_status_found_format", adapter.Name, discovery.ExecutablePath, auth)
            : Localization.FormatCurrent("i18n.settings_vm.ai_cli_status_missing_format", adapter.Name, discovery.Message, auth);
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
        AiCliStatusMessage = Localization.TCurrent("i18n.settings_vm.ai_cli_refreshed") + AiCliStatusMessage;
    }

    [RelayCommand]
    private async Task CheckAiCliAuthAsync()
    {
        if (SelectedAiCliAdapter is not { } adapter)
        {
            AiCliStatusMessage = Localization.TCurrent("i18n.settings_vm.ai_cli_check_select");
            return;
        }
        var id = adapter.Id;
        var path = AiCliPath;
        AiCliStatusMessage = Localization.FormatCurrent("i18n.settings_vm.ai_cli_checking_format", adapter.Name);
        var result = await CheckCliAuthCoreAsync(id, path);
        AiCliStatusMessage = Localization.FormatCurrent("i18n.settings_vm.ai_cli_result_format", adapter.Name, result.Message);
    }

    public async Task<AiCliAuthResult> RefreshCliAuthAsync(string adapterId, string? executablePath = null, TimeSpan? timeout = null)
    {
        var adapter = Attoy.Ai.AiCliAdapters.Find(adapterId);
        var result = await CheckCliAuthCoreAsync(adapterId, executablePath, timeout);
        if (adapter is not null) AiCliStatusMessage = Localization.FormatCurrent("i18n.settings_vm.ai_cli_result_format", adapter.Name, result.Message);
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
            AiCliStatusMessage = Localization.TCurrent("i18n.settings_vm.ai_cli_login_select");
            return;
        }
        var discovery = AiCliDiscovery.Discover(adapter.Id, AiCliPath);
        if (!discovery.Installed)
        {
            AiCliStatusMessage = Localization.FormatCurrent("i18n.settings_vm.ai_cli_result_format", adapter.Name, discovery.Message);
            return;
        }
        var preset = Attoy.Ai.AiCliAdapters.Find(adapter.Id);
        AiCliStatusMessage = preset?.LoginClearsCredentials == true
            ? Localization.FormatCurrent("i18n.settings_vm.ai_cli_login_confirm_format", adapter.Name)
            : Localization.FormatCurrent("i18n.settings_vm.ai_cli_login_opening_format", adapter.Name);
        OpenCliLoginRequested?.Invoke(adapter.Id, discovery.ExecutablePath);
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void ApplyAiPreset()
    {
        if (SelectedAiPreset is not { } preset)
        {
            AiProviderStatusMessage = Localization.TCurrent("i18n.settings_vm.ai_provider_select_preset");
            return;
        }
        AiProviderName = preset.Name;
        SelectedAiProviderKind = AiProviderKindOptions.FirstOrDefault(o => o.Value == preset.Kind) ?? AiProviderKindOptions[0];
        AiProviderEndpoint = preset.Endpoint;
        AiProviderModel = preset.SuggestedModel;
        AiProviderApiKey = string.Empty;
        SelectedAiReasoningEffort = AiReasoningOptions[0];
        AiProviderStatusMessage = Localization.FormatCurrent("i18n.settings_vm.ai_provider_preset_applied_format", preset.Name);
    }

    public void RefreshAiProviders()
    {
        AiProviders.Clear();
        if (_aiProviders is null) return;
        try
        {
            foreach (var provider in _aiProviders.List()) AiProviders.Add(new AiProviderItem(provider));
        }
        catch (Exception ex) { AiProviderStatusMessage = Localization.FormatCurrent("i18n.settings_vm.ai_provider_read_failed_format", ex.Message); }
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
            AiProviderStatusMessage = Localization.TCurrent("i18n.settings_vm.ai_provider_select_update");
            return;
        }
        var id = SelectedAiProvider.Id;
        var existing = _aiProviders.Get(id);
        var revision = _aiProviders.GetRevision(id);
        if (existing is null || revision is null)
        {
            AiProviderStatusMessage = Localization.TCurrent("i18n.settings_vm.ai_provider_not_found");
            return;
        }
        var isCli = SelectedAiProviderKind.Value == AiProviderKind.LocalCli;
        if (isCli && SelectedAiCliAdapter is null)
        {
            AiProviderStatusMessage = Localization.TCurrent("i18n.settings_vm.ai_cli_select_adapter");
            return;
        }
        if (!isCli && !string.IsNullOrEmpty(AiProviderApiKey) && _vault is not { IsUnlocked: true })
        {
            AiProviderStatusMessage = Localization.TCurrent("i18n.settings_vm.ai_provider_vault_locked");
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
            AiProviderStatusMessage = Localization.FormatCurrent("i18n.settings_vm.ai_provider_updated_format", updated.Name);
        }
        catch (AiProviderValidationException ex) { AiProviderStatusMessage = string.Join("；", ex.Errors); }
        catch (Exception ex) when (ex is Attoy.Security.VaultException or Attoy.Core.Records.ConfigStoreException or Attoy.Core.Records.ConfigConflictException)
        {
            AiProviderStatusMessage = Localization.FormatCurrent("i18n.settings_vm.ai_provider_update_failed_format", ex.Message);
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
                message = Localization.TCurrent("i18n.settings_vm.ai_cli_no_discovery");
            }
            AiModels.Clear();
            foreach (var model in models) AiModels.Add(model);
            if (!string.IsNullOrWhiteSpace(AiProviderModel) && !AiModels.Contains(AiProviderModel, StringComparer.OrdinalIgnoreCase))
                AiModels.Add(AiProviderModel);
            if (string.IsNullOrWhiteSpace(AiProviderModel) && AiModels.Count > 0)
                AiProviderModel = AiModels[0];
            AiProviderModelsStatus = Localization.FormatCurrent("i18n.settings_vm.ai_provider_models_cli_format", message);
            return;
        }
        if (_aiClient is null) { AiProviderModelsStatus = Localization.TCurrent("i18n.settings_vm.ai_client_unavailable"); return; }
        var endpoint = AiProviderEndpoint?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(endpoint) || !Uri.TryCreate(endpoint, UriKind.Absolute, out _))
        {
            AiProviderModelsStatus = Localization.TCurrent("i18n.settings_vm.ai_endpoint_invalid");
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
        AiProviderModelsStatus = Localization.TCurrent("i18n.settings_vm.ai_models_fetching");
        try
        {
            var models = await _aiClient.ListModelsAsync(provider, string.IsNullOrWhiteSpace(apiKey) ? null : apiKey);
            AiModels.Clear();
            foreach (var model in models) AiModels.Add(model);
            if (!string.IsNullOrWhiteSpace(AiProviderModel) && !AiModels.Contains(AiProviderModel))
                AiModels.Add(AiProviderModel);
            if (string.IsNullOrWhiteSpace(AiProviderModel) && AiModels.Count > 0)
                AiProviderModel = AiModels[0];
            AiProviderModelsStatus = Localization.FormatCurrent("i18n.settings_vm.ai_models_fetched_format", models.Count);
        }
        catch (OperationCanceledException)
        {
            AiProviderModelsStatus = Localization.TCurrent("i18n.settings_vm.ai_models_fetch_cancelled");
        }
        catch (Exception ex) when (ex is AiProviderException or HttpRequestException or TaskCanceledException or NotSupportedException or IOException)
        {
            AiProviderModelsStatus = Localization.FormatCurrent("i18n.settings_vm.ai_models_fetch_failed_format", ex is TaskCanceledException ? Localization.TCurrent("i18n.settings_vm.ai_models_fetch_timeout") : ex.Message);
        }
    }

    [RelayCommand]
    private void AddAiProvider()
    {
        if (_aiProviders is null) { AiProviderStatusMessage = Localization.TCurrent("i18n.settings_vm.ai_provider_catalog_unavailable"); return; }
        if (SelectedAiProvider is not null)
        {
            AiProviderStatusMessage = Localization.TCurrent("i18n.settings_vm.ai_provider_add_deselect_first");
            return;
        }
        var isCli = SelectedAiProviderKind.Value == AiProviderKind.LocalCli;
        if (isCli && SelectedAiCliAdapter is null)
        {
            AiProviderStatusMessage = Localization.TCurrent("i18n.settings_vm.ai_cli_select_adapter");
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
                    AiProviderStatusMessage = Localization.TCurrent("i18n.settings_vm.ai_provider_vault_locked");
                    return;
                }
                _vault.SetSecret(provider.ApiKeyVaultName, AiProviderApiKey);
            }
            AiProviderName = string.Empty;
            AiProviderModel = string.Empty;
            AiProviderApiKey = string.Empty;
            SelectedAiProvider = null;
            RefreshAiProviders();
            AiProviderStatusMessage = Localization.FormatCurrent("i18n.settings_vm.ai_provider_added_format", provider.Name);
        }
        catch (AiProviderValidationException ex) { AiProviderStatusMessage = string.Join("；", ex.Errors); }
        catch (Exception ex) when (ex is Attoy.Security.VaultException or Attoy.Core.Records.ConfigStoreException)
        {
            AiProviderStatusMessage = Localization.FormatCurrent("i18n.settings_vm.ai_provider_add_failed_format", ex.Message);
        }
    }

    [RelayCommand]
    private void DeleteAiProvider()
    {
        if (_aiProviders is null || SelectedAiProvider is null) { AiProviderStatusMessage = Localization.TCurrent("i18n.settings_vm.ai_provider_select_delete"); return; }
        try
        {
            var id = SelectedAiProvider.Id;
            var vaultName = SelectedAiProvider.Provider.ApiKeyVaultName;
            _aiProviders.Delete(id);
            try { if (_vault is { IsUnlocked: true } && !string.IsNullOrEmpty(vaultName)) _vault.DeleteSecret(vaultName); } catch (Exception) { }
            SelectedAiProvider = null;
            RefreshAiProviders();
            AiProviderStatusMessage = Localization.TCurrent("i18n.settings_vm.ai_provider_deleted");
        }
        catch (Exception ex) when (ex is Attoy.Core.Records.ConfigStoreException or Attoy.Core.Records.ConfigConflictException)
        {
            AiProviderStatusMessage = Localization.FormatCurrent("i18n.settings_vm.ai_provider_delete_failed_format", ex.Message);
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
