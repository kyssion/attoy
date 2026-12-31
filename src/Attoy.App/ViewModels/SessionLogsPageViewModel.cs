using System.Collections.ObjectModel;
using System.Globalization;
using Attoy.App.Services;
using Attoy.Core.Logging;
using Attoy.Infrastructure.Logging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Attoy.App.ViewModels;

public sealed record SessionLogListItem(SessionLogEntry Entry)
{
    public string Id => Entry.Id;
    public string Label => Entry.Label;
    public string KindBadge => Entry.Kind == "ssh" ? "SSH" : Localization.TCurrent("i18n.page_vm.session_logs.kind_local");
    public string Subtitle => Entry.Kind == "ssh"
        ? $"{(string.IsNullOrEmpty(Entry.User) ? "" : Entry.User + "@")}{Entry.Address}"
        : Localization.TCurrent("i18n.page_vm.session_logs.subtitle_local_terminal");
    public string TimeText => Entry.StartedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
    public string StateText => Entry.EndedAt is null
        ? Localization.TCurrent("i18n.page_vm.session_logs.state_open")
        : Localization.TCurrent("i18n.page_vm.session_logs.state_ended");
    public string DurationText => Entry.DurationMs <= 0 ? "-" : FormatDuration(Entry.DurationMs);
    public string DetailLine => Localization.FormatCurrent("i18n.page_vm.session_logs.detail_line_format", Subtitle, StateText, DurationText) +
        (Entry.InputCount > 0 ? Localization.FormatCurrent("i18n.page_vm.session_logs.detail_inputs_format", Entry.InputCount) : string.Empty) +
        (string.IsNullOrEmpty(Entry.CloseReason) ? string.Empty : $" · {Entry.CloseReason}");

    private static string FormatDuration(long ms)
    {
        var span = TimeSpan.FromMilliseconds(ms);
        return span.TotalHours >= 1 ? $"{(int)span.TotalHours}h {span.Minutes}m" : span.TotalMinutes >= 1 ? $"{(int)span.TotalMinutes}m {span.Seconds}s" : $"{span.Seconds}s";
    }
}

public sealed record SessionLogInputItem(SessionLogInput Input)
{
    public string TimeText => Input.Timestamp.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
    public string Text => Input.Text;
}

public sealed record SessionLogFilterOption(string Value, string Label);

public sealed partial class SessionLogsPageViewModel : PageViewModel
{
    private readonly SessionLogStore _store;

    public SessionLogsPageViewModel(SessionLogStore store)
    {
        _store = store;
        _selectedKindFilter = KindFilterOptions[0];
        _selectedStateFilter = StateFilterOptions[0];
        Refresh();
    }

    public override string Title => Localization.TCurrent("i18n.page_vm.session_logs.title");
    public override string Subtitle => Localization.TCurrent("i18n.page_vm.session_logs.subtitle");
    public IReadOnlyList<SessionLogFilterOption> KindFilterOptions { get; } =
    [
        new("all", Localization.TCurrent("i18n.page_vm.session_logs.filter_kind_all")),
        new("ssh", "SSH"),
        new("local", Localization.TCurrent("i18n.page_vm.session_logs.kind_local")),
    ];
    public IReadOnlyList<SessionLogFilterOption> StateFilterOptions { get; } =
    [
        new("all", Localization.TCurrent("i18n.page_vm.session_logs.filter_state_all")),
        new("ended", Localization.TCurrent("i18n.page_vm.session_logs.state_ended")),
        new("open", Localization.TCurrent("i18n.page_vm.session_logs.state_open")),
    ];
    public ObservableCollection<SessionLogListItem> Entries { get; } = [];
    public ObservableCollection<SessionLogInputItem> Inputs { get; } = [];
    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private SessionLogFilterOption _selectedKindFilter;
    [ObservableProperty] private SessionLogFilterOption _selectedStateFilter;
    [ObservableProperty] private bool _includeInputsInExport;
    [ObservableProperty] private SessionLogListItem? _selectedEntry;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private bool _isClearConfirming;
    [ObservableProperty] private string _emptyText = Localization.TCurrent("i18n.page_vm.session_logs.empty_text");
    public bool HasEntries => Entries.Count > 0;
    public bool HasStatus => !string.IsNullOrWhiteSpace(StatusMessage);

    partial void OnStatusMessageChanged(string value) => OnPropertyChanged(nameof(HasStatus));
    partial void OnSearchQueryChanged(string value) => Refresh();
    partial void OnSelectedKindFilterChanged(SessionLogFilterOption value) => Refresh();
    partial void OnSelectedStateFilterChanged(SessionLogFilterOption value) => Refresh();
    partial void OnSelectedEntryChanged(SessionLogListItem? value) => LoadInputs(value);

    public void Refresh()
    {
        try
        {
            var selectedId = SelectedEntry?.Id;
            Entries.Clear();
            var kind = SelectedKindFilter?.Value is "ssh" or "local" ? SelectedKindFilter.Value : null;
            bool? ended = SelectedStateFilter?.Value switch { "ended" => true, "open" => false, _ => null };
            foreach (var entry in _store.Query(SearchQuery, kind: kind, ended: ended))
                Entries.Add(new SessionLogListItem(entry));
            OnPropertyChanged(nameof(HasEntries));
            OnPropertyChanged(nameof(EmptyText));
            if (selectedId is not null) SelectedEntry = Entries.FirstOrDefault(e => e.Id == selectedId);
            if (SelectedEntry is null) Inputs.Clear();
        }
        catch (Exception ex)
        {
            StatusMessage = Localization.TCurrent("i18n.page_vm.session_logs.error_load_logs_failed_prefix") + ex.Message;
        }
    }

    public bool ExportJson(string path)
    {
        try
        {
            var entries = Entries.Select(item => item.Entry).ToList();
            var includeInputs = IncludeInputsInExport;
            var json = SessionLogExport.ExportJson(entries,
                includeInputs ? sessionId => _store.GetInputs(sessionId) : null);
            File.WriteAllText(path, json);
            StatusMessage = Localization.FormatCurrent("i18n.page_vm.session_logs.status_exported_json_format", entries.Count, path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            StatusMessage = Localization.TCurrent("i18n.page_vm.session_logs.error_export_logs_failed_prefix") + ex.Message;
            return false;
        }
    }

    public bool ExportCsv(string path)
    {
        try
        {
            var entries = Entries.Select(item => item.Entry).ToList();
            File.WriteAllText(path, SessionLogExport.ExportCsv(entries));
            StatusMessage = Localization.FormatCurrent("i18n.page_vm.session_logs.status_exported_csv_format", entries.Count, path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            StatusMessage = Localization.TCurrent("i18n.page_vm.session_logs.error_export_logs_failed_prefix") + ex.Message;
            return false;
        }
    }

    private void LoadInputs(SessionLogListItem? item)
    {
        Inputs.Clear();
        if (item is null) return;
        try
        {
            foreach (var input in _store.GetInputs(item.Id)) Inputs.Add(new SessionLogInputItem(input));
        }
        catch (Exception ex)
        {
            StatusMessage = Localization.TCurrent("i18n.page_vm.session_logs.error_load_inputs_failed_prefix") + ex.Message;
        }
    }

    [RelayCommand]
    private void RefreshEntries() => Refresh();

    [RelayCommand]
    private void RequestClear()
    {
        IsClearConfirming = true;
        StatusMessage = Localization.TCurrent("i18n.page_vm.session_logs.clear_confirm_text");
    }

    [RelayCommand]
    private void CancelClear()
    {
        IsClearConfirming = false;
        StatusMessage = string.Empty;
    }

    [RelayCommand]
    private void ConfirmClear()
    {
        try
        {
            _store.Clear();
            SelectedEntry = null;
            Inputs.Clear();
            IsClearConfirming = false;
            Refresh();
            StatusMessage = Localization.TCurrent("i18n.page_vm.session_logs.status_cleared");
        }
        catch (Exception ex)
        {
            StatusMessage = Localization.TCurrent("i18n.page_vm.session_logs.error_clear_failed_prefix") + ex.Message;
            IsClearConfirming = false;
        }
    }
}
