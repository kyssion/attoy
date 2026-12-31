using System.Collections.ObjectModel;
using Attoy.App.Services;
using Attoy.Core.Highlights;
using Attoy.Core.Hosts;
using Attoy.Core.Identities;
using Attoy.Core.Settings;
using Attoy.Core.Triggers;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Attoy.App.ViewModels;

public sealed partial class BuiltInHighlightItem : ObservableObject
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Pattern { get; init; } = string.Empty;
    public string Color { get; init; } = string.Empty;
    [ObservableProperty] private bool _isEnabled = true;
    internal Action? Changed;
    partial void OnIsEnabledChanged(bool value) => Changed?.Invoke();
}

/// <summary>Settings category view-model for highlight rules, output triggers, password identities and autofill.</summary>
public sealed partial class AutomationSettingsViewModel : ObservableObject
{
    private readonly SettingsService _settings;
    private readonly Attoy.Security.VaultStore? _vault;
    private readonly HighlightCatalog? _highlights;
    private readonly TriggerCatalog? _triggers;
    private readonly IdentityCatalog? _identities;
    private readonly AutofillCatalog? _autofill;
    private readonly HostCatalog? _hosts;
    private readonly Action<string, object> _setSetting;
    private readonly Action<string> _setStatus;
    private bool _loadingHighlightBuiltins;
    private bool _loading;

    public AutomationSettingsViewModel(
        SettingsService settings,
        Attoy.Security.VaultStore? vault,
        HighlightCatalog? highlights,
        TriggerCatalog? triggers,
        IdentityCatalog? identities,
        AutofillCatalog? autofill,
        HostCatalog? hosts,
        Action<string, object> setSetting,
        Action<string> setStatus)
    {
        _settings = settings;
        _vault = vault;
        _highlights = highlights;
        _triggers = triggers;
        _identities = identities;
        _autofill = autofill;
        _hosts = hosts;
        _setSetting = setSetting;
        _setStatus = setStatus;
        _selectedAutofillAction = AutofillActionOptions[0];
        _selectedAutofillIdentity = new AutofillIdentityOption(string.Empty,
            Localization.TCurrent("settings.automation.autofill_identity_none"));
        _selectedTriggerAction = TriggerActionOptions[0];
    }

    public ObservableCollection<HighlightRuleListItem> HighlightRules { get; } = [];
    [ObservableProperty] private HighlightRuleListItem? _selectedHighlightRule;
    [ObservableProperty] private string _highlightName = string.Empty;
    [ObservableProperty] private string _highlightPattern = string.Empty;
    [ObservableProperty] private string _highlightColor = "yellow";
    [ObservableProperty] private bool _highlightRegex;
    [ObservableProperty] private bool _highlightCaseSensitive;
    [ObservableProperty] private string _highlightStatusMessage = string.Empty;
    public bool HasHighlightStatus => !string.IsNullOrWhiteSpace(HighlightStatusMessage);
    public ObservableCollection<BuiltInHighlightItem> HighlightBuiltins { get; } = [];
    public IReadOnlyList<ThemeOption> HighlightColorOptions { get; private set; } =
    [
        new("yellow", Localization.TCurrent("settings.automation.color_yellow")),
        new("red", Localization.TCurrent("settings.automation.color_red")),
        new("green", Localization.TCurrent("settings.automation.color_green")),
        new("cyan", Localization.TCurrent("settings.automation.color_cyan")),
        new("blue", Localization.TCurrent("settings.automation.color_blue")),
        new("magenta", Localization.TCurrent("settings.automation.color_magenta")),
        new("orange", Localization.TCurrent("settings.automation.color_orange")),
        new("white", Localization.TCurrent("settings.automation.color_white")),
    ];
    [ObservableProperty] private ThemeOption? _selectedHighlightColorOption;
    public Avalonia.Media.IBrush HighlightColorBrush => ParseHighlightBrush(HighlightColor);
    public int BuiltInHighlightCount => BuiltInHighlightRules.All.Count;
    public string BuiltInHighlightDescription => Localization.FormatCurrent("settings.highlight.builtin_description",
        BuiltInHighlightCount);

    public ObservableCollection<TriggerRuleItem> TriggerRules { get; } = [];
    [ObservableProperty] private TriggerRuleItem? _selectedTriggerRule;
    [ObservableProperty] private string _triggerName = string.Empty;
    [ObservableProperty] private string _triggerPattern = string.Empty;
    [ObservableProperty] private bool _triggerRegex = true;
    [ObservableProperty] private bool _triggerCaseSensitive;
    [ObservableProperty] private bool _triggerInstant;
    [ObservableProperty] private bool _triggerOncePerSession;
    [ObservableProperty] private string _triggerCooldownText = "0";
    [ObservableProperty] private TriggerActionOption _selectedTriggerAction;
    [ObservableProperty] private string _triggerActionText = string.Empty;
    [ObservableProperty] private bool _triggerActionAppendEnter;
    [ObservableProperty] private bool _triggerActionVaultParameter;
    [ObservableProperty] private string _triggerActionDelayText = "0";
    [ObservableProperty] private string _triggerHostId = string.Empty;
    [ObservableProperty] private string _triggerHostGroup = string.Empty;
    public ObservableCollection<HostOption> TriggerHostOptions { get; } = [];
    [ObservableProperty] private HostOption? _selectedTriggerHost;
    [ObservableProperty] private string _triggerStatusMessage = string.Empty;
    public bool HasTriggerStatus => !string.IsNullOrWhiteSpace(TriggerStatusMessage);
    public IReadOnlyList<TriggerActionOption> TriggerActionOptions { get; private set; } =
    [
        new(TriggerActionKind.Notify, Localization.TCurrent("settings.automation.action_notify")),
        new(TriggerActionKind.Alert, Localization.TCurrent("settings.automation.action_alert")),
        new(TriggerActionKind.SendText, Localization.TCurrent("settings.automation.action_send_text")),
        new(TriggerActionKind.RingBell, Localization.TCurrent("settings.automation.action_ring_bell")),
        new(TriggerActionKind.SetTitle, Localization.TCurrent("settings.automation.action_set_title")),
        new(TriggerActionKind.RunCommand, Localization.TCurrent("settings.automation.action_run_command")),
        new(TriggerActionKind.HighlightText, Localization.TCurrent("settings.automation.action_highlight_text")),
        new(TriggerActionKind.HighlightLine, Localization.TCurrent("settings.automation.action_highlight_line")),
        new(TriggerActionKind.Hyperlink, Localization.TCurrent("settings.automation.action_hyperlink")),
        new(TriggerActionKind.InjectData, Localization.TCurrent("settings.automation.action_inject_data")),
        new(TriggerActionKind.ReportDirectory, Localization.TCurrent("settings.automation.action_report_directory")),
        new(TriggerActionKind.StopProcessing, Localization.TCurrent("settings.automation.action_stop_processing")),
    ];

    public ObservableCollection<IdentityListItem> Identities { get; } = [];
    [ObservableProperty] private IdentityListItem? _selectedIdentity;
    [ObservableProperty] private string _identityName = string.Empty;
    [ObservableProperty] private string _identityUsername = string.Empty;
    [ObservableProperty] private string _identityPassword = string.Empty;
    [ObservableProperty] private string _identityStatusMessage = string.Empty;
    public bool HasIdentityStatus => !string.IsNullOrWhiteSpace(IdentityStatusMessage);
    public ObservableCollection<AutofillRuleItem> AutofillRules { get; } = [];
    public ObservableCollection<AutofillIdentityOption> AutofillIdentityOptions { get; } = [];
    [ObservableProperty] private AutofillRuleItem? _selectedAutofillRule;
    [ObservableProperty] private string _autofillName = string.Empty;
    [ObservableProperty] private string _autofillPattern = string.Empty;
    [ObservableProperty] private bool _autofillRegex;
    [ObservableProperty] private AutofillActionOption _selectedAutofillAction;
    [ObservableProperty] private AutofillIdentityOption _selectedAutofillIdentity;
    [ObservableProperty] private string _autofillText = string.Empty;
    [ObservableProperty] private string _autofillScope = string.Empty;
    [ObservableProperty] private bool _autofillSendWithoutConfirm;
    [ObservableProperty] private string _autofillPriorityText = "10";
    [ObservableProperty] private string _autofillStatusMessage = string.Empty;
    public bool HasAutofillStatus => !string.IsNullOrWhiteSpace(AutofillStatusMessage);
    public IReadOnlyList<AutofillActionOption> AutofillActionOptions { get; private set; } =
    [
        new(AutofillActionKind.Password, Localization.TCurrent("settings.automation.autofill_action_password")),
        new(AutofillActionKind.Text, Localization.TCurrent("settings.automation.autofill_action_text")),
        new(AutofillActionKind.Totp, Localization.TCurrent("settings.automation.autofill_action_totp")),
    ];

    public event Action? HighlightRulesChanged;
    public event Action? TriggerRulesChanged;

    public void NotifyLocalizationChanged()
    {
        var color = SelectedHighlightColorOption?.Value;
        var triggerAction = SelectedTriggerAction?.Value;
        var autofillAction = SelectedAutofillAction?.Value;
        var highlightId = SelectedHighlightRule?.Id;
        var triggerId = SelectedTriggerRule?.Id;
        var autofillId = SelectedAutofillRule?.Id;
        _loading = true;
        try
        {
            HighlightColorOptions =
            [
                new("yellow", Localization.TCurrent("settings.automation.color_yellow")),
                new("red", Localization.TCurrent("settings.automation.color_red")),
                new("green", Localization.TCurrent("settings.automation.color_green")),
                new("cyan", Localization.TCurrent("settings.automation.color_cyan")),
                new("blue", Localization.TCurrent("settings.automation.color_blue")),
                new("magenta", Localization.TCurrent("settings.automation.color_magenta")),
                new("orange", Localization.TCurrent("settings.automation.color_orange")),
                new("white", Localization.TCurrent("settings.automation.color_white")),
            ];
            TriggerActionOptions =
            [
                new(TriggerActionKind.Notify, Localization.TCurrent("settings.automation.action_notify")),
                new(TriggerActionKind.Alert, Localization.TCurrent("settings.automation.action_alert")),
                new(TriggerActionKind.SendText, Localization.TCurrent("settings.automation.action_send_text")),
                new(TriggerActionKind.RingBell, Localization.TCurrent("settings.automation.action_ring_bell")),
                new(TriggerActionKind.SetTitle, Localization.TCurrent("settings.automation.action_set_title")),
                new(TriggerActionKind.RunCommand, Localization.TCurrent("settings.automation.action_run_command")),
                new(TriggerActionKind.HighlightText, Localization.TCurrent("settings.automation.action_highlight_text")),
                new(TriggerActionKind.HighlightLine, Localization.TCurrent("settings.automation.action_highlight_line")),
                new(TriggerActionKind.Hyperlink, Localization.TCurrent("settings.automation.action_hyperlink")),
                new(TriggerActionKind.InjectData, Localization.TCurrent("settings.automation.action_inject_data")),
                new(TriggerActionKind.ReportDirectory, Localization.TCurrent("settings.automation.action_report_directory")),
                new(TriggerActionKind.StopProcessing, Localization.TCurrent("settings.automation.action_stop_processing")),
            ];
            AutofillActionOptions =
            [
                new(AutofillActionKind.Password, Localization.TCurrent("settings.automation.autofill_action_password")),
                new(AutofillActionKind.Text, Localization.TCurrent("settings.automation.autofill_action_text")),
                new(AutofillActionKind.Totp, Localization.TCurrent("settings.automation.autofill_action_totp")),
            ];
            OnPropertyChanged(nameof(HighlightColorOptions));
            OnPropertyChanged(nameof(TriggerActionOptions));
            OnPropertyChanged(nameof(AutofillActionOptions));
            SelectedHighlightColorOption = HighlightColorOptions.FirstOrDefault(o => o.Value == color) ?? HighlightColorOptions.FirstOrDefault(o => o.Value == HighlightColor);
            SelectedTriggerAction = TriggerActionOptions.FirstOrDefault(o => o.Value == triggerAction) ?? TriggerActionOptions[0];
            SelectedAutofillAction = AutofillActionOptions.FirstOrDefault(o => o.Value == autofillAction) ?? AutofillActionOptions[0];
            RefreshHighlightRules();
            SelectedHighlightRule = HighlightRules.FirstOrDefault(r => r.Id == highlightId);
            RefreshTriggerRules();
            SelectedTriggerRule = TriggerRules.FirstOrDefault(r => r.Id == triggerId);
            RefreshIdentityAndAutofill();
            SelectedAutofillRule = AutofillRules.FirstOrDefault(r => r.Id == autofillId);
        }
        finally { _loading = false; }
        OnPropertyChanged(nameof(BuiltInHighlightDescription));
    }

    public void RefreshHighlightRules()
    {
        HighlightRules.Clear();
        HighlightBuiltins.Clear();
        if (_highlights is null) return;
        try
        {
            foreach (var rule in _highlights.List()) HighlightRules.Add(new HighlightRuleListItem(rule));
            var disabled = new HashSet<string>(ReadDisabledHighlightBuiltins(), StringComparer.Ordinal);
            _loadingHighlightBuiltins = true;
            foreach (var rule in BuiltInHighlightRules.All)
            {
                var item = new BuiltInHighlightItem
                {
                    Id = rule.Id, Name = rule.Name, Pattern = rule.Pattern, Color = rule.Color,
                    IsEnabled = !disabled.Contains(rule.Id),
                };
                item.Changed = PersistDisabledHighlightBuiltins;
                HighlightBuiltins.Add(item);
            }
            _loadingHighlightBuiltins = false;
            if (SelectedHighlightColorOption is null)
                SelectedHighlightColorOption = HighlightColorOptions.FirstOrDefault(o => o.Value == HighlightColor);
        }
        catch (Exception ex)
        {
            _loadingHighlightBuiltins = false;
            HighlightStatusMessage = Localization.FormatCurrent("settings.automation.highlight_read_failed_format", ex.Message);
        }
    }

    private IReadOnlyList<string> ReadDisabledHighlightBuiltins()
    {
        try { return _settings.Get<List<string>>("highlight_disabled_builtins") ?? []; }
        catch (Exception) { return []; }
    }

    private void PersistDisabledHighlightBuiltins()
    {
        if (_loadingHighlightBuiltins) return;
        try
        {
            var disabled = HighlightBuiltins.Where(item => !item.IsEnabled).Select(item => item.Id).ToList();
            _setSetting("highlight_disabled_builtins", disabled);
            HighlightStatusMessage = disabled.Count == 0
                ? Localization.TCurrent("settings.automation.builtin_all_enabled")
                : Localization.FormatCurrent("settings.automation.builtin_disabled_format", disabled.Count);
            HighlightRulesChanged?.Invoke();
        }
        catch (Exception ex) when (ex is SettingException or Attoy.Core.Records.ConfigConflictException)
        {
            HighlightStatusMessage = Localization.FormatCurrent("settings.automation.builtin_save_failed_format", ex.Message);
        }
    }

    partial void OnSelectedHighlightColorOptionChanged(ThemeOption? value)
    {
        if (_loading || value is null) return;
        HighlightColor = value.Value;
    }

    partial void OnHighlightColorChanged(string value)
    {
        OnPropertyChanged(nameof(HighlightColorBrush));
        if (_loading) return;
        var match = HighlightColorOptions.FirstOrDefault(o => string.Equals(o.Value, value?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (!ReferenceEquals(SelectedHighlightColorOption, match))
        {
            _loading = true;
            SelectedHighlightColorOption = match;
            _loading = false;
        }
    }

    private static Avalonia.Media.IBrush ParseHighlightBrush(string? value)
    {
        var color = Attoy.Core.Highlights.HighlightColor.Parse(value);
        return new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.FromRgb(color.R, color.G, color.B));
    }

    public bool ReorderHighlightRule(string sourceId, string targetId)
    {
        if (_highlights is null || string.IsNullOrWhiteSpace(sourceId) || string.IsNullOrWhiteSpace(targetId) || sourceId == targetId) return false;
        var ordered = _highlights.List().ToList();
        var sourceIndex = ordered.FindIndex(r => r.Id == sourceId);
        var targetIndex = ordered.FindIndex(r => r.Id == targetId);
        if (sourceIndex < 0 || targetIndex < 0) return false;
        var moved = ordered[sourceIndex];
        ordered.RemoveAt(sourceIndex);
        if (sourceIndex < targetIndex) targetIndex--;
        targetIndex = Math.Clamp(targetIndex, 0, ordered.Count);
        ordered.Insert(targetIndex, moved);
        try
        {
            for (var i = 0; i < ordered.Count; i++)
            {
                var revision = _highlights.GetRevision(ordered[i].Id);
                if (revision is null) continue;
                _highlights.Update(ordered[i] with { Priority = 1000 - i }, revision);
            }
            RefreshHighlightRules();
            SelectedHighlightRule = HighlightRules.FirstOrDefault(r => r.Id == sourceId);
            HighlightStatusMessage = Localization.TCurrent("settings.automation.highlight_reordered");
            HighlightRulesChanged?.Invoke();
            return true;
        }
        catch (Exception ex) when (ex is HighlightValidationException or Attoy.Core.Records.ConfigStoreException or Attoy.Core.Records.ConfigConflictException)
        {
            HighlightStatusMessage = Localization.FormatCurrent("settings.automation.highlight_reorder_failed_format", ex.Message);
            RefreshHighlightRules();
            return false;
        }
    }

    [RelayCommand]
    private void AddHighlightRule()
    {
        if (_highlights is null)
        {
            HighlightStatusMessage = Localization.TCurrent("settings.automation.highlight_unavailable");
            return;
        }
        try
        {
            var rule = new HighlightRule
            {
                Name = HighlightName,
                Pattern = HighlightPattern,
                IsRegex = HighlightRegex,
                CaseSensitive = HighlightCaseSensitive,
                Color = HighlightColor,
                Priority = 10,
            };
            var saved = _highlights.Add(rule);
            RefreshHighlightRules();
            HighlightName = string.Empty;
            HighlightPattern = string.Empty;
            HighlightStatusMessage = Localization.FormatCurrent("settings.automation.highlight_added_format", saved.Name);
            HighlightRulesChanged?.Invoke();
        }
        catch (HighlightValidationException ex)
        {
            HighlightStatusMessage = string.Join(Localization.TCurrent("common.list_separator"), ex.Errors);
        }
        catch (Exception ex) when (ex is SettingException or Attoy.Core.Records.ConfigStoreException)
        {
            HighlightStatusMessage = Localization.FormatCurrent("settings.automation.add_failed_format", ex.Message);
        }
    }

    [RelayCommand]
    private void DeleteHighlightRule()
    {
        if (_highlights is null || SelectedHighlightRule is null)
        {
            HighlightStatusMessage = Localization.TCurrent("settings.automation.highlight_delete_select");
            return;
        }
        try
        {
            _highlights.Delete(SelectedHighlightRule.Id);
            SelectedHighlightRule = null;
            RefreshHighlightRules();
            HighlightStatusMessage = Localization.TCurrent("settings.automation.highlight_deleted");
            HighlightRulesChanged?.Invoke();
        }
        catch (Exception ex) when (ex is Attoy.Core.Records.ConfigStoreException or Attoy.Core.Records.ConfigConflictException)
        {
            HighlightStatusMessage = Localization.FormatCurrent("settings.automation.delete_failed_format", ex.Message);
        }
    }

    public void ImportHighlightRules(string path)
    {
        if (_highlights is null)
        {
            HighlightStatusMessage = Localization.TCurrent("settings.automation.highlight_unavailable");
            return;
        }
        try
        {
            var parsed = HighlightRuleImportExport.Parse(File.ReadAllText(path));
            var existing = _highlights.List();
            var added = 0;
            foreach (var rule in parsed.Rules)
            {
                if (existing.Any(e => e.Pattern == rule.Pattern && e.IsRegex == rule.IsRegex && e.CaseSensitive == rule.CaseSensitive)) continue;
                _highlights.Add(rule);
                added++;
            }
            RefreshHighlightRules();
            HighlightRulesChanged?.Invoke();
            var skipped = parsed.Skipped > 0
                ? Localization.FormatCurrent("settings.automation.import_skipped_format", parsed.Skipped)
                : string.Empty;
            var details = parsed.Messages.Count > 0
                ? " · " + string.Join(Localization.TCurrent("common.list_separator"), parsed.Messages.Take(2))
                : string.Empty;
            HighlightStatusMessage = Localization.FormatCurrent("settings.automation.highlight_imported_format", added, skipped, details);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HighlightValidationException or System.Text.Json.JsonException)
        {
            HighlightStatusMessage = Localization.FormatCurrent("settings.automation.import_failed_format", ex.Message);
        }
    }

    public void ExportHighlightRules(string path)
    {
        if (_highlights is null)
        {
            HighlightStatusMessage = Localization.TCurrent("settings.automation.highlight_unavailable");
            return;
        }
        try
        {
            File.WriteAllText(path, HighlightRuleImportExport.ExportJson(_highlights.List()));
            HighlightStatusMessage = Localization.FormatCurrent("settings.automation.highlight_exported_format", path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            HighlightStatusMessage = Localization.FormatCurrent("settings.automation.export_failed_format", ex.Message);
        }
    }

    public void RefreshTriggerHostOptions()
    {
        var previous = TriggerHostId;
        TriggerHostOptions.Clear();
        TriggerHostOptions.Add(new HostOption(string.Empty, Localization.TCurrent("settings.automation.trigger_all_hosts")));
        if (_hosts is not null)
        {
            try
            {
                foreach (var host in _hosts.List().Where(h => h.Protocol == HostProtocol.Ssh).OrderBy(h => h.Label, StringComparer.OrdinalIgnoreCase))
                    TriggerHostOptions.Add(new HostOption(host.Id, $"{host.Label} ({host.User}@{host.Address}:{host.Port})"));
            }
            catch (Exception) { }
        }
        _loading = true;
        SelectedTriggerHost = TriggerHostOptions.FirstOrDefault(o => o.Value == previous) ?? TriggerHostOptions[0];
        TriggerHostId = SelectedTriggerHost?.Value ?? string.Empty;
        _loading = false;
    }

    partial void OnSelectedTriggerHostChanged(HostOption? value)
    {
        if (_loading || value is null) return;
        TriggerHostId = value.Value;
    }

    public void RefreshTriggerRules()
    {
        TriggerRules.Clear();
        RefreshTriggerHostOptions();
        if (_triggers is null) return;
        try
        {
            foreach (var rule in _triggers.List()) TriggerRules.Add(new TriggerRuleItem(rule));
        }
        catch (Exception ex) { TriggerStatusMessage = Localization.FormatCurrent("settings.automation.trigger_read_failed_format", ex.Message); }
    }

    [RelayCommand]
    private void AddTriggerRule()
    {
        if (_triggers is null)
        {
            TriggerStatusMessage = Localization.TCurrent("settings.automation.trigger_unavailable");
            return;
        }
        if (!int.TryParse(TriggerCooldownText.Trim(), out var cooldown) || cooldown is < 0 or > 3600)
        {
            TriggerStatusMessage = Localization.TCurrent("settings.automation.trigger_cooldown_invalid");
            return;
        }
        if (!int.TryParse(string.IsNullOrWhiteSpace(TriggerActionDelayText) ? "0" : TriggerActionDelayText.Trim(), out var delayMs) || delayMs is < 0 or > 60000)
        {
            TriggerStatusMessage = Localization.TCurrent("settings.automation.trigger_delay_invalid");
            return;
        }
        try
        {
            var rule = new TriggerRule
            {
                Name = TriggerName,
                Pattern = TriggerPattern,
                IsRegex = TriggerRegex,
                CaseSensitive = TriggerCaseSensitive,
                Instant = TriggerInstant,
                OncePerSession = TriggerOncePerSession,
                CooldownSeconds = cooldown,
                HostId = TriggerHostId.Trim(),
                HostGroup = TriggerHostGroup.Trim(),
                Actions = [new TriggerAction
                {
                    Kind = SelectedTriggerAction.Value, Text = TriggerActionText,
                    AppendEnter = TriggerActionAppendEnter, DelayMs = delayMs,
                    VaultParameter = TriggerActionVaultParameter,
                }],
            };
            var saved = _triggers.Add(rule);
            RefreshTriggerRules();
            TriggerName = string.Empty;
            TriggerPattern = string.Empty;
            TriggerActionText = string.Empty;
            TriggerActionDelayText = "0";
            TriggerActionVaultParameter = false;
            TriggerHostGroup = string.Empty;
            TriggerStatusMessage = Localization.FormatCurrent("settings.automation.trigger_added_format", saved.Name);
            TriggerRulesChanged?.Invoke();
        }
        catch (TriggerValidationException ex)
        {
            TriggerStatusMessage = string.Join(Localization.TCurrent("common.list_separator"), ex.Errors);
        }
        catch (Exception ex) when (ex is Attoy.Core.Records.ConfigStoreException or Attoy.Core.Records.ConfigConflictException)
        {
            TriggerStatusMessage = Localization.FormatCurrent("settings.automation.add_failed_format", ex.Message);
        }
    }

    [RelayCommand]
    private void DeleteTriggerRule()
    {
        if (_triggers is null || SelectedTriggerRule is null)
        {
            TriggerStatusMessage = Localization.TCurrent("settings.automation.trigger_delete_select");
            return;
        }
        try
        {
            _triggers.Delete(SelectedTriggerRule.Id);
            SelectedTriggerRule = null;
            RefreshTriggerRules();
            TriggerStatusMessage = Localization.TCurrent("settings.automation.trigger_deleted");
            TriggerRulesChanged?.Invoke();
        }
        catch (Exception ex) when (ex is Attoy.Core.Records.ConfigStoreException or Attoy.Core.Records.ConfigConflictException)
        {
            TriggerStatusMessage = Localization.FormatCurrent("settings.automation.delete_failed_format", ex.Message);
        }
    }

    public void ImportTriggerRules(string path)
    {
        if (_triggers is null)
        {
            TriggerStatusMessage = Localization.TCurrent("settings.automation.trigger_unavailable");
            return;
        }
        try
        {
            var parsed = TriggerImportExport.Parse(File.ReadAllText(path));
            var existing = _triggers.List();
            var added = 0;
            foreach (var rule in parsed.Rules)
            {
                if (existing.Any(e => e.Pattern == rule.Pattern && e.Actions.Count == rule.Actions.Count && e.Actions[0].Kind == rule.Actions[0].Kind)) continue;
                _triggers.Add(rule);
                added++;
            }
            RefreshTriggerRules();
            TriggerRulesChanged?.Invoke();
            var skipped = parsed.Skipped > 0
                ? Localization.FormatCurrent("settings.automation.import_skipped_format", parsed.Skipped)
                : string.Empty;
            var details = parsed.Messages.Count > 0
                ? " · " + string.Join(Localization.TCurrent("common.list_separator"), parsed.Messages.Take(2))
                : string.Empty;
            TriggerStatusMessage = Localization.FormatCurrent("settings.automation.trigger_imported_format", added, skipped, details);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TriggerValidationException or System.Text.Json.JsonException)
        {
            TriggerStatusMessage = Localization.FormatCurrent("settings.automation.import_failed_format", ex.Message);
        }
    }

    public void ExportTriggerRules(string path)
    {
        if (_triggers is null)
        {
            TriggerStatusMessage = Localization.TCurrent("settings.automation.trigger_unavailable");
            return;
        }
        try
        {
            File.WriteAllText(path, TriggerImportExport.ExportJson(_triggers.List()));
            TriggerStatusMessage = Localization.FormatCurrent("settings.automation.trigger_exported_format", path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TriggerStatusMessage = Localization.FormatCurrent("settings.automation.export_failed_format", ex.Message);
        }
    }

    public void RefreshIdentityAndAutofill()
    {
        Identities.Clear();
        if (_identities is not null)
        {
            try
            {
                foreach (var identity in _identities.List()) Identities.Add(new IdentityListItem(identity));
            }
            catch (Exception ex) { IdentityStatusMessage = Localization.FormatCurrent("settings.automation.identity_read_failed_format", ex.Message); }
        }
        var previousIdentity = SelectedAutofillIdentity?.Value ?? string.Empty;
        var noneLabel = Localization.TCurrent("settings.automation.autofill_identity_none");
        AutofillIdentityOptions.Clear();
        AutofillIdentityOptions.Add(new AutofillIdentityOption(string.Empty, noneLabel));
        foreach (var item in Identities) AutofillIdentityOptions.Add(new AutofillIdentityOption(item.Id, item.Summary));
        SelectedAutofillIdentity = AutofillIdentityOptions.FirstOrDefault(o => o.Value == previousIdentity) ?? AutofillIdentityOptions[0];

        AutofillRules.Clear();
        if (_autofill is not null)
        {
            try
            {
                var fixedLabel = Localization.TCurrent("settings.automation.identity_fixed_text");
                var unknownLabel = Localization.TCurrent("settings.automation.identity_unknown");
                foreach (var rule in _autofill.List())
                {
                    var identityLabel = rule.IdentityId is null ? fixedLabel : Identities.FirstOrDefault(i => i.Id == rule.IdentityId)?.Summary ?? unknownLabel;
                    AutofillRules.Add(new AutofillRuleItem(rule, identityLabel));
                }
            }
            catch (Exception ex) { AutofillStatusMessage = Localization.FormatCurrent("settings.automation.autofill_read_failed_format", ex.Message); }
        }
    }

    [RelayCommand]
    private void AddIdentity()
    {
        if (_identities is null)
        {
            IdentityStatusMessage = Localization.TCurrent("settings.automation.identity_unavailable");
            return;
        }
        if (string.IsNullOrWhiteSpace(IdentityName))
        {
            IdentityStatusMessage = Localization.TCurrent("settings.automation.identity_name_required");
            return;
        }
        if (string.IsNullOrEmpty(IdentityPassword))
        {
            IdentityStatusMessage = Localization.TCurrent("settings.automation.identity_password_required");
            return;
        }
        if (_vault is null || !_vault.IsUnlocked)
        {
            IdentityStatusMessage = Localization.TCurrent("settings.automation.identity_vault_locked");
            return;
        }
        try
        {
            var saved = _identities.Add(new Identity { Name = IdentityName, Username = IdentityUsername });
            _vault.SetSecret(saved.VaultName, IdentitySecret.Serialize(new IdentitySecret(IdentityPassword)));
            IdentityName = string.Empty;
            IdentityUsername = string.Empty;
            IdentityPassword = string.Empty;
            RefreshIdentityAndAutofill();
            IdentityStatusMessage = Localization.FormatCurrent("settings.automation.identity_saved_format", saved.Name);
        }
        catch (Exception ex) when (ex is IdentityValidationException or Attoy.Security.VaultException or Attoy.Core.Records.ConfigStoreException)
        {
            IdentityStatusMessage = Localization.FormatCurrent("settings.automation.save_failed_format", ex.Message);
        }
    }

    [RelayCommand]
    private void DeleteIdentity()
    {
        if (_identities is null || SelectedIdentity is null)
        {
            IdentityStatusMessage = Localization.TCurrent("settings.automation.identity_delete_select");
            return;
        }
        try
        {
            _identities.Delete(SelectedIdentity.Id);
            try { _vault?.DeleteSecret(SelectedIdentity.Identity.VaultName); } catch (Exception) { }
            SelectedIdentity = null;
            RefreshIdentityAndAutofill();
            IdentityStatusMessage = Localization.TCurrent("settings.automation.identity_deleted");
        }
        catch (Exception ex) when (ex is Attoy.Core.Records.ConfigStoreException or Attoy.Core.Records.ConfigConflictException)
        {
            IdentityStatusMessage = Localization.FormatCurrent("settings.automation.delete_failed_format", ex.Message);
        }
    }

    [RelayCommand]
    private void AddAutofillRule()
    {
        if (_autofill is null)
        {
            AutofillStatusMessage = Localization.TCurrent("settings.automation.autofill_unavailable");
            return;
        }
        if (!int.TryParse(AutofillPriorityText.Trim(), out var priority) || priority is < -1000 or > 1000)
        {
            AutofillStatusMessage = Localization.TCurrent("settings.automation.autofill_priority_invalid");
            return;
        }
        try
        {
            var rule = new AutofillRule
            {
                Name = AutofillName,
                Pattern = AutofillPattern,
                IsRegex = AutofillRegex,
                Action = SelectedAutofillAction.Value,
                IdentityId = string.IsNullOrEmpty(SelectedAutofillIdentity.Value) ? null : SelectedAutofillIdentity.Value,
                Text = AutofillText,
                Scope = AutofillScope,
                SendWithoutConfirm = AutofillSendWithoutConfirm,
                Priority = priority,
            };
            var saved = _autofill.Add(rule);
            AutofillName = string.Empty;
            AutofillPattern = string.Empty;
            AutofillText = string.Empty;
            AutofillScope = string.Empty;
            RefreshIdentityAndAutofill();
            AutofillStatusMessage = Localization.FormatCurrent("settings.automation.autofill_added_format", saved.Name);
        }
        catch (AutofillValidationException ex)
        {
            AutofillStatusMessage = string.Join(Localization.TCurrent("common.list_separator"), ex.Errors);
        }
        catch (Exception ex) when (ex is Attoy.Core.Records.ConfigStoreException or Attoy.Core.Records.ConfigConflictException)
        {
            AutofillStatusMessage = Localization.FormatCurrent("settings.automation.add_failed_format", ex.Message);
        }
    }

    [RelayCommand]
    private void DeleteAutofillRule()
    {
        if (_autofill is null || SelectedAutofillRule is null)
        {
            AutofillStatusMessage = Localization.TCurrent("settings.automation.autofill_delete_select");
            return;
        }
        try
        {
            _autofill.Delete(SelectedAutofillRule.Id);
            SelectedAutofillRule = null;
            RefreshIdentityAndAutofill();
            AutofillStatusMessage = Localization.TCurrent("settings.automation.autofill_deleted");
        }
        catch (Exception ex) when (ex is Attoy.Core.Records.ConfigStoreException or Attoy.Core.Records.ConfigConflictException)
        {
            AutofillStatusMessage = Localization.FormatCurrent("settings.automation.delete_failed_format", ex.Message);
        }
    }
}
