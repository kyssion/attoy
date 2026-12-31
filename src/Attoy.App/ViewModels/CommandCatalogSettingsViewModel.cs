using Attoy.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Attoy.App.ViewModels;

/// <summary>Dedicated settings category view-model for the online command catalog endpoint.</summary>
public sealed partial class CommandCatalogSettingsViewModel : ObservableObject
{
    private readonly Attoy.Core.Settings.SettingsService _settings;
    private readonly Action<string, object> _setSetting;
    private readonly Func<string> _dataDirectoryProvider;
    private bool _loading;
    private string DataDirectory => _dataDirectoryProvider();

    public CommandCatalogSettingsViewModel(Attoy.Core.Settings.SettingsService settings, Action<string, object> setSetting, Func<string> dataDirectoryProvider)
    {
        _settings = settings;
        _setSetting = setSetting;
        _dataDirectoryProvider = dataDirectoryProvider;
        Initialize();
    }

    [ObservableProperty] private string _commandCatalogUrl = string.Empty;
    [ObservableProperty] private string _commandCatalogStatusMessage = string.Empty;
    [ObservableProperty] private bool _isUpdatingCommandCatalog;

    public bool HasCommandCatalogStatus => !string.IsNullOrWhiteSpace(CommandCatalogStatusMessage);
    partial void OnCommandCatalogStatusMessageChanged(string value) => OnPropertyChanged(nameof(HasCommandCatalogStatus));
    public event Action? Updated;

    partial void OnCommandCatalogUrlChanged(string value)
    {
        if (_loading) return;
        var clean = (value ?? string.Empty).Trim();
        if (clean.Length > 2048 || clean.Any(char.IsControl))
        {
            CommandCatalogStatusMessage = Localization.TCurrent("i18n.settings_vm.catalog_url_invalid");
            return;
        }
        try
        {
            _setSetting("command_catalog_url", clean);
            CommandCatalogStatusMessage = string.IsNullOrEmpty(clean) ? Localization.TCurrent("i18n.settings_vm.catalog_url_cleared") : Localization.TCurrent("i18n.settings_vm.catalog_url_saved");
        }
        catch (Exception ex) when (ex is Attoy.Core.Settings.SettingException or Attoy.Core.Records.ConfigConflictException)
        {
            CommandCatalogStatusMessage = Localization.FormatCurrent("i18n.settings_vm.catalog_url_save_failed_format", ex.Message);
        }
    }

    public void Initialize()
    {
        _loading = true;
        try
        {
            CommandCatalogUrl = _settings.GetString("command_catalog_url");
            CommandCatalogStatusMessage = string.Empty;
        }
        catch (Exception) { CommandCatalogStatusMessage = Localization.TCurrent("i18n.settings_vm.catalog_url_read_failed"); }
        finally { _loading = false; }
    }

    [RelayCommand]
    private async Task UpdateCommandCatalogAsync()
    {
        if (IsUpdatingCommandCatalog) return;
        var urls = CommandCatalogUrl.Split([',', ';', ' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (urls.Length == 0)
        {
            CommandCatalogStatusMessage = Localization.TCurrent("i18n.settings_vm.catalog_url_required");
            return;
        }
        if (string.IsNullOrWhiteSpace(DataDirectory))
        {
            CommandCatalogStatusMessage = Localization.TCurrent("i18n.settings_vm.catalog_data_directory_unavailable");
            return;
        }
        IsUpdatingCommandCatalog = true;
        CommandCatalogStatusMessage = Localization.TCurrent("i18n.settings_vm.catalog_updating");
        try
        {
            var result = await new CommandCatalogUpdater().FetchAsync(urls);
            if (!result.Success)
            {
                CommandCatalogStatusMessage = Localization.FormatCurrent("i18n.settings_vm.catalog_update_failed_format", result.Error) +
                    (result.Attempts.Count > 0 ? " · " + string.Join("；", result.Attempts) : string.Empty);
                return;
            }
            CommandCatalogStore.Save(CommandCatalogStore.PathFor(DataDirectory), result.Commands);
            CommandCatalogStatusMessage = Localization.FormatCurrent("i18n.settings_vm.catalog_updated_format", result.Commands.Count, string.Join("；", result.Attempts));
            Updated?.Invoke();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            CommandCatalogStatusMessage = Localization.FormatCurrent("i18n.settings_vm.catalog_save_failed_format", ex.Message);
        }
        finally { IsUpdatingCommandCatalog = false; }
    }
}
