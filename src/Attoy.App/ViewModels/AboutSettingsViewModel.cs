using System.Collections.ObjectModel;
using System.Diagnostics;
using Attoy.App.Services;
using Attoy.Core.Settings;

namespace Attoy.App.ViewModels;

/// <summary>Dedicated settings category view-model for diagnostics, logs, release notes and overridden-setting recovery.</summary>
public sealed partial class AboutSettingsViewModel : CommunityToolkit.Mvvm.ComponentModel.ObservableObject
{
    private readonly Attoy.Core.Settings.SettingsService _settings;
    private readonly Attoy.Infrastructure.Storage.ConfigStore? _store;
    private readonly Func<string> _dataDirectoryProvider;
    private readonly Func<string> _logDirectoryProvider;
    private readonly Action<string, object> _setSetting;
    private readonly Action _syncAllControls;
    private readonly Action<string> _applyTheme;
    private readonly Func<string, IReadOnlyList<string>> _keysForCategory;
    private readonly Func<string?> _selectedCategoryId;
    private readonly Action<string> _setStatus;
    private bool _loading;

    public AboutSettingsViewModel(
        Attoy.Core.Settings.SettingsService settings,
        Attoy.Infrastructure.Storage.ConfigStore? store,
        Func<string> dataDirectoryProvider,
        Func<string> logDirectoryProvider,
        Action<string, object> setSetting,
        Action syncAllControls,
        Action<string> applyTheme,
        Func<string, IReadOnlyList<string>> keysForCategory,
        Func<string?> selectedCategoryId,
        Action<string> setStatus)
    {
        _settings = settings;
        _store = store;
        _dataDirectoryProvider = dataDirectoryProvider;
        _logDirectoryProvider = logDirectoryProvider;
        _setSetting = setSetting;
        _syncAllControls = syncAllControls;
        _applyTheme = applyTheme;
        _keysForCategory = keysForCategory;
        _selectedCategoryId = selectedCategoryId;
        _setStatus = setStatus;
        Initialize();
    }

    private string DataDirectory => _dataDirectoryProvider();
    private string LogDirectory => _logDirectoryProvider();
    public event Action? SettingsResetAll;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private bool _privacyMask;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string _logRetentionDaysText = "30";
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string _diagnosticsPreviewText = string.Empty;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string _diagnosticsCopyStatus = string.Empty;
    public ObservableCollection<string> DiagnosticsAuditItems { get; } = [];
    public void Initialize()
    {
        _loading = true;
        try
        {
            PrivacyMask = _settings.GetBool("privacy_mask");
            LogRetentionDaysText = _settings.GetInt("log_retention_days").ToString();
        }
        catch (Exception) { }
        finally { _loading = false; }
    }

    public void RefreshSettings()
    {
        try
        {
            _loading = true;
            PrivacyMask = _settings.GetBool("privacy_mask");
            LogRetentionDaysText = _settings.GetInt("log_retention_days").ToString();
            _loading = false;
            OnPropertyChanged(nameof(RecentErrorsText));
            OnPropertyChanged(nameof(HasRecentErrors));
        }
        catch (Exception) { _loading = false; }
    }

    public void NotifySelectionChanged() => OnPropertyChanged(nameof(SettingOverrideSummary));

    public void RefreshDiagnosticsAuditItems()
    {
        DiagnosticsAuditItems.Clear();
        DiagnosticsAuditItems.Add(Localization.TCurrent("settings.diagnostics.item1"));
        DiagnosticsAuditItems.Add(Localization.TCurrent("settings.diagnostics.item2"));
        DiagnosticsAuditItems.Add(Localization.TCurrent("settings.diagnostics.item3"));
        DiagnosticsAuditItems.Add(Localization.TCurrent("settings.diagnostics.item4"));
    }
    public bool HasRecentErrors => Attoy.App.Services.AppLog.RecentErrors.Count > 0;
    public string RecentErrorsText => Attoy.App.Services.AppLog.RecentErrors.Count == 0
        ? Localization.TCurrent("i18n.settings_vm.about_no_recent_errors")
        : string.Join("\n", Attoy.App.Services.AppLog.RecentErrors.TakeLast(50));
    public bool HasDiagnosticsPreview => !string.IsNullOrWhiteSpace(DiagnosticsPreviewText);
    public bool HasDiagnosticsCopyStatus => !string.IsNullOrWhiteSpace(DiagnosticsCopyStatus);
    partial void OnDiagnosticsPreviewTextChanged(string value) => OnPropertyChanged(nameof(HasDiagnosticsPreview));
    partial void OnDiagnosticsCopyStatusChanged(string value) => OnPropertyChanged(nameof(HasDiagnosticsCopyStatus));
    public event Action? DiagnosticsPreviewRequested;
    public event Action? ClearApplicationLogsRequested;

    public void SetDiagnosticsPreview(string text)
    {
        DiagnosticsPreviewText = text ?? string.Empty;
        DiagnosticsCopyStatus = Localization.TCurrent("i18n.settings_vm.about_diagnostics_preview_generated");
    }

    public void ClearDiagnosticsPreview()
    {
        DiagnosticsPreviewText = string.Empty;
        DiagnosticsCopyStatus = string.Empty;
    }

    partial void OnPrivacyMaskChanged(bool value)
    {
        if (_loading) return;
        try { _setSetting("privacy_mask", value); SettingsResetAll?.Invoke(); _setStatus(value ? Localization.TCurrent("i18n.settings_vm.about_privacy_mask_enabled") : Localization.TCurrent("i18n.settings_vm.about_privacy_mask_disabled")); }
        catch (Exception ex) when (ex is SettingException or Attoy.Core.Records.ConfigConflictException) { _setStatus(Localization.FormatCurrent("i18n.settings_vm.about_privacy_mask_save_failed_format", ex.Message)); }
    }

    partial void OnLogRetentionDaysTextChanged(string value)
    {
        if (_loading) return;
        if (!int.TryParse(value, out var days) || days is < 0 or > 3650) { _setStatus(Localization.TCurrent("i18n.settings_vm.about_log_retention_invalid")); return; }
        try
        {
            _setSetting("log_retention_days", days);
            var pruned = LogRetentionService.Prune(LogDirectory, days);
            _setStatus(days == 0 ? Localization.TCurrent("i18n.settings_vm.about_log_retention_disabled") : Localization.FormatCurrent("i18n.settings_vm.about_log_retention_saved_format", days, pruned));
        }
        catch (Exception ex) when (ex is SettingException or Attoy.Core.Records.ConfigConflictException) { _setStatus(Localization.FormatCurrent("i18n.settings_vm.about_log_retention_save_failed_format", ex.Message)); }
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void PreviewDiagnostics()
    {
        DiagnosticsCopyStatus = Localization.TCurrent("i18n.settings_vm.about_diagnostics_generating");
        DiagnosticsPreviewRequested?.Invoke();
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void CloseDiagnosticsPreview() => ClearDiagnosticsPreview();

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void ClearRecentErrors()
    {
        AppLog.ClearRecentErrors();
        OnPropertyChanged(nameof(RecentErrorsText));
        OnPropertyChanged(nameof(HasRecentErrors));
        DiagnosticsCopyStatus = Localization.TCurrent("i18n.settings_vm.about_recent_errors_cleared");
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void ClearApplicationLogs()
    {
        ClearApplicationLogsLocal();
        ClearApplicationLogsRequested?.Invoke();
    }

    public void ClearApplicationLogsLocal()
    {
        var removed = LogRetentionService.Clear(LogDirectory);
        DiagnosticsCopyStatus = Localization.FormatCurrent("i18n.settings_vm.about_logs_cleared_format", removed);
        _setStatus(DiagnosticsCopyStatus);
    }

    public string ReleaseNotes
    {
        get
        {
            try
            {
                using var stream = typeof(AboutSettingsViewModel).Assembly.GetManifestResourceStream("Attoy.App.Resources.changelog.md");
                if (stream is not null)
                {
                    using var reader = new StreamReader(stream, System.Text.Encoding.UTF8);
                    var text = reader.ReadToEnd().Replace("{version}", AppVersion.Value, StringComparison.Ordinal).Trim();
                    if (text.Length > 0) return text;
                }
            }
            catch (Exception) { }
            return Localization.FormatCurrent("i18n.settings_vm.about_release_notes_fallback_format", AppVersion.Value);
        }
    }

    public string SettingOverrideSummary
    {
        get
        {
            var id = _selectedCategoryId() ?? string.Empty;
            var keys = OverriddenSettingKeys(id);
            return keys.Count == 0
                ? Localization.TCurrent("i18n.settings_vm.about_override_all_default")
                : Localization.FormatCurrent("i18n.settings_vm.about_override_modified_format", keys.Count, string.Join("、", keys.Take(6))) + (keys.Count > 6 ? "…" : string.Empty);
        }
    }

    public IReadOnlyList<string> OverriddenSettingKeys(string categoryId)
    {
        var result = new List<string>();
        foreach (var key in _keysForCategory(categoryId))
        {
            if (!_settings.Registry.TryGet(key, out var definition)) continue;
            var kind = SettingsService.RecordKind(definition.Scope);
            var record = _store?.GetRecord(kind, key);
            if (record is { Deleted: false }) result.Add(key);
        }
        return result;
    }

    public bool IsSettingOverridden(string key)
    {
        if (!_settings.Registry.TryGet(key, out var definition)) return false;
        var record = _store?.GetRecord(SettingsService.RecordKind(definition.Scope), key);
        return record is { Deleted: false };
    }

    public bool ResetSingleSetting(string key)
    {
        try
        {
            _settings.Reset(key);
            _syncAllControls();
            if (key == "theme") _applyTheme(_settings.GetString("theme"));
            OnPropertyChanged(nameof(SettingOverrideSummary));
            _setStatus(Localization.FormatCurrent("i18n.settings_vm.about_reset_single_saved_format", key));
            SettingsResetAll?.Invoke();
            return true;
        }
        catch (Exception ex) when (ex is SettingException or Attoy.Core.Records.ConfigConflictException)
        {
            _setStatus(Localization.FormatCurrent("i18n.settings_vm.about_reset_single_failed_format", ex.Message));
            return false;
        }
    }

    public bool OpenDataDirectory()
    {
        if (string.IsNullOrWhiteSpace(DataDirectory)) return false;
        return TryOpenPath(DataDirectory);
    }

    public bool OpenLogDirectory()
    {
        if (string.IsNullOrWhiteSpace(LogDirectory)) return false;
        try { Directory.CreateDirectory(LogDirectory); } catch (Exception) { return false; }
        return TryOpenPath(LogDirectory);
    }

    public string ExportLogBundle(string destinationPath, string diagnosticsText)
    {
        var path = LogBundleService.ExportZip(LogDirectory, diagnosticsText, destinationPath);
        _setStatus(Localization.FormatCurrent("i18n.settings_vm.about_log_bundle_exported_format", path));
        return path;
    }

    private static bool TryOpenPath(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
