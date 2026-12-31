using Attoy.App.Services;
using Attoy.Core.Settings;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Attoy.Security;

namespace Attoy.App.ViewModels;

public sealed record McpNamedTokenItem(Attoy.Mcp.McpNamedToken Token)
{
    public string Id => Token.Id;
    public string Name => Token.Name;
    public string Summary => $"{Token.Name} · {Token.AccessLevel} · {Token.CreatedAt.ToLocalTime():yyyy-MM-dd HH:mm}";
}

/// <summary>Dedicated settings category view-model for MCP server configuration and named tokens.</summary>
public sealed partial class McpSettingsViewModel : ObservableObject
{
    private const string McpTokenSecret = "mcp:token";
    private readonly SettingsService _settings;
    private readonly VaultStore? _vault;
    private readonly Attoy.Mcp.McpTokenStore? _mcpTokens;
    private readonly Action<string, object> _setSetting;
    private readonly Func<string, string?> _readVaultSecret;

    public McpSettingsViewModel(SettingsService settings, VaultStore? vault, Attoy.Mcp.McpTokenStore? mcpTokens,
        Action<string, object> setSetting, Func<string, string?> readVaultSecret)
    {
        _settings = settings;
        _vault = vault;
        _mcpTokens = mcpTokens;
        _setSetting = setSetting;
        _readVaultSecret = readVaultSecret;
        Initialize();
    }
    public IReadOnlyList<ThemeOption> McpAccessOptions { get; private set; } = [];
    public System.Collections.ObjectModel.ObservableCollection<McpNamedTokenItem> McpNamedTokens { get; } = [];
    [ObservableProperty] private string _mcpTokenName = string.Empty;
    [ObservableProperty] private ThemeOption _selectedMcpNamedTokenAccess = new("observe", Localization.TCurrent("i18n.settings_vm.mcp_access_observe_short"));
    [ObservableProperty] private McpNamedTokenItem? _selectedMcpNamedToken;
    [ObservableProperty] private string _mcpNewToken = string.Empty;
    [ObservableProperty] private string _mcpNamedTokenStatus = string.Empty;
    public bool HasMcpNewToken => !string.IsNullOrWhiteSpace(McpNewToken);
    public bool HasMcpNamedTokenStatus => !string.IsNullOrWhiteSpace(McpNamedTokenStatus);
    public bool HasMcpTokenStore => _mcpTokens is not null;
    partial void OnMcpNewTokenChanged(string value) => OnPropertyChanged(nameof(HasMcpNewToken));
    partial void OnMcpNamedTokenStatusChanged(string value) => OnPropertyChanged(nameof(HasMcpNamedTokenStatus));
    [ObservableProperty] private bool _mcpEnabled;
    [ObservableProperty] private string _mcpHost = "127.0.0.1";
    [ObservableProperty] private string _mcpPortText = "17890";
    [ObservableProperty] private ThemeOption _selectedMcpAccess = new("observe", Localization.TCurrent("i18n.settings_vm.mcp_access_observe_short"));
    [ObservableProperty] private bool _mcpAllowRemote;
    [ObservableProperty] private string _mcpToken = string.Empty;
    [ObservableProperty] private string _mcpStatusMessage = Localization.TCurrent("i18n.settings_vm.mcp_status_disabled");
    public IReadOnlyList<Attoy.Mcp.McpClientPreset> McpClientPresets => Attoy.Mcp.McpClientPresets.All;
    [ObservableProperty] private Attoy.Mcp.McpClientPreset? _selectedMcpPreset;
    [ObservableProperty] private string _mcpPresetConfig = string.Empty;
    public bool HasMcpStatus => !string.IsNullOrWhiteSpace(McpStatusMessage);
    public bool McpIsRunning { get; private set; }
    public event Action? SettingsChanged;

    partial void OnMcpStatusMessageChanged(string value) => OnPropertyChanged(nameof(HasMcpStatus));
    partial void OnSelectedMcpPresetChanged(Attoy.Mcp.McpClientPreset? value) => RefreshMcpPresetConfig();
    partial void OnMcpTokenChanged(string value) => RefreshMcpPresetConfig();
    partial void OnMcpHostChanged(string value) => RefreshMcpPresetConfig();
    partial void OnMcpPortTextChanged(string value) => RefreshMcpPresetConfig();

    public void Initialize()
    {
        McpAccessOptions =
        [
            new ThemeOption("observe", Localization.TCurrent("i18n.settings_vm.mcp_access_observe")),
            new ThemeOption("ask", Localization.TCurrent("i18n.settings_vm.mcp_access_ask")),
            new ThemeOption("all", Localization.TCurrent("i18n.settings_vm.mcp_access_all")),
        ];
        RefreshControls();
        SelectedMcpPreset ??= McpClientPresets.FirstOrDefault();
        RefreshMcpPresetConfig();
        SelectedMcpNamedTokenAccess = McpAccessOptions[0];
        RefreshMcpTokens();
    }

    private void RefreshMcpTokens()
    {
        McpNamedTokens.Clear();
        if (_mcpTokens is null) return;
        foreach (var token in _mcpTokens.List()) McpNamedTokens.Add(new McpNamedTokenItem(token));
    }

    private static Attoy.Mcp.McpAccessLevel ParseAccess(string? value) => value switch
    {
        "ask" => Attoy.Mcp.McpAccessLevel.Ask,
        "all" => Attoy.Mcp.McpAccessLevel.All,
        _ => Attoy.Mcp.McpAccessLevel.Observe,
    };

    [RelayCommand]
    private void CreateMcpNamedToken()
    {
        if (_mcpTokens is null) { McpNamedTokenStatus = Localization.TCurrent("i18n.settings_vm.mcp_named_token_store_unavailable"); return; }
        try
        {
            var created = _mcpTokens.Create(McpTokenName, ParseAccess(SelectedMcpNamedTokenAccess?.Value));
            McpNewToken = created.Plaintext;
            McpTokenName = string.Empty;
            McpNamedTokenStatus = Localization.FormatCurrent("i18n.settings_vm.mcp_named_token_created_format", created.Token.Name);
            RefreshMcpTokens();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            McpNamedTokenStatus = Localization.FormatCurrent("i18n.settings_vm.mcp_named_token_create_failed_format", ex.Message);
        }
    }

    [RelayCommand]
    private void DeleteMcpNamedToken()
    {
        if (_mcpTokens is null || SelectedMcpNamedToken is null)
        {
            McpNamedTokenStatus = Localization.TCurrent("i18n.settings_vm.mcp_named_token_revoke_select");
            return;
        }
        _mcpTokens.Revoke(SelectedMcpNamedToken.Id);
        McpNamedTokenStatus = Localization.FormatCurrent("i18n.settings_vm.mcp_named_token_revoked_format", SelectedMcpNamedToken.Name);
        SelectedMcpNamedToken = null;
        RefreshMcpTokens();
    }

    private void RefreshMcpPresetConfig()
    {
        if (SelectedMcpPreset is not { } preset) return;
        var host = string.IsNullOrWhiteSpace(McpHost) ? "127.0.0.1" : McpHost.Trim();
        if (host is "0.0.0.0" or "*" or "::") host = "127.0.0.1";
        if (host.Contains(':') && !host.StartsWith('[')) host = "[" + host + "]";
        var port = int.TryParse(McpPortText, out var value) && value is > 0 and <= 65535 ? value : 17890;
        var token = string.IsNullOrWhiteSpace(McpToken) ? "<MCP_TOKEN>" : McpToken;
        try
        {
            McpPresetConfig = Attoy.Mcp.McpClientPresets.Render(preset.Id, $"http://{host}:{port}/mcp", token);
        }
        catch (ArgumentException)
        {
            McpPresetConfig = string.Empty;
        }
    }

    public void RefreshControls()
    {
        try
        {
            McpEnabled = _settings.GetBool("mcp_enabled");
            McpHost = _settings.GetString("mcp_host");
            McpPortText = _settings.GetInt("mcp_port").ToString();
            var access = _settings.GetString("mcp_access");
            SelectedMcpAccess = McpAccessOptions.FirstOrDefault(o => o.Value == access) ?? McpAccessOptions[0];
            McpAllowRemote = _settings.GetBool("mcp_allow_remote");
        }
        catch (Exception) { }
        RefreshMcpPresetConfig();
    }

    public void SetMcpStatus(string message, bool running)
    {
        McpIsRunning = running;
        McpStatusMessage = message;
    }

    [RelayCommand]
    private void SaveMcpSettings()
    {
        try
        {
            if (string.IsNullOrWhiteSpace(McpHost)) throw new InvalidOperationException(Localization.TCurrent("i18n.settings_vm.mcp_error_host_required"));
            if (!int.TryParse(McpPortText, out var port) || port is < 1 or > 65535)
                throw new InvalidOperationException(Localization.TCurrent("i18n.settings_vm.mcp_error_port_invalid"));
            var access = SelectedMcpAccess?.Value ?? "observe";
            if (!string.IsNullOrEmpty(McpToken) && _vault is not { IsUnlocked: true })
                throw new InvalidOperationException(Localization.TCurrent("i18n.settings_vm.mcp_error_vault_locked_token"));
            var savedToken = !string.IsNullOrEmpty(McpToken) ? McpToken : _readVaultSecret(McpTokenSecret);
            if (McpEnabled && string.IsNullOrEmpty(savedToken))
                throw new InvalidOperationException(Localization.TCurrent("i18n.settings_vm.mcp_error_token_required"));
            if (McpAllowRemote && (savedToken?.Length ?? 0) < 16)
                throw new InvalidOperationException(Localization.TCurrent("i18n.settings_vm.mcp_error_token_too_short"));
            _setSetting("mcp_enabled", McpEnabled);
            _setSetting("mcp_host", McpHost.Trim());
            _setSetting("mcp_port", port);
            _setSetting("mcp_access", access);
            _setSetting("mcp_allow_remote", McpAllowRemote);
            if (!string.IsNullOrEmpty(McpToken))
            {
                _vault!.SetSecret(McpTokenSecret, McpToken);
                McpToken = string.Empty;
            }
            RefreshMcpPresetConfig();
            McpStatusMessage = McpEnabled ? Localization.TCurrent("i18n.settings_vm.mcp_saved_applying") : Localization.TCurrent("i18n.settings_vm.mcp_saved_disabled");
            SettingsChanged?.Invoke();
        }
        catch (Exception ex) when (ex is InvalidOperationException or SettingException or Attoy.Core.Records.ConfigConflictException or Attoy.Security.VaultException)
        {
            McpStatusMessage = Localization.FormatCurrent("i18n.settings_vm.mcp_save_failed_format", ex.Message);
        }
    }
}
