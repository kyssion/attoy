using System.Collections.ObjectModel;
using Attoy.App.Services;
using Attoy.Protocols.Ssh;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Attoy.App.ViewModels;

public sealed record KnownHostEntryItem(KnownHostEntry Entry)
{
    public string HostsDisplay => string.Join(", ", Entry.HostPatterns);
    public string MarkerDisplay => Entry.Marker switch
    {
        "@revoked" => Localization.TCurrent("i18n.vm.known_hosts.marker_revoked"),
        "@cert-authority" => Localization.TCurrent("i18n.vm.known_hosts.marker_cert_authority"),
        null => Localization.TCurrent("i18n.vm.known_hosts.marker_trusted"),
        _ => Entry.Marker,
    };
    public bool IsRevoked => Entry.Marker == "@revoked";
    public string KeyType => Entry.KeyType;
    public string Fingerprint => KnownHostsStore.Fingerprint(Entry.KeyData);
    public string Comment => Entry.Comment ?? string.Empty;
    public bool HasComment => !string.IsNullOrEmpty(Entry.Comment);
    public string SummaryLine => $"{MarkerDisplay} · {Entry.KeyType}";
    public string FlagsDisplay
    {
        get
        {
            var flags = new List<string>();
            if (Entry.Hashed) flags.Add(Localization.TCurrent("i18n.vm.known_hosts.flag_hashed"));
            if (Entry.HostPatterns.Any(pattern => pattern.Contains('*') || pattern.Contains('?'))) flags.Add(Localization.TCurrent("i18n.vm.known_hosts.flag_wildcard"));
            if (Entry.HostPatterns.Any(pattern => pattern.StartsWith('!'))) flags.Add(Localization.TCurrent("i18n.vm.known_hosts.flag_negation"));
            flags.Add(Localization.FormatCurrent("i18n.vm.known_hosts.line_number_format", Entry.LineNumber));
            return string.Join(" · ", flags);
        }
    }

    public bool Matches(string query) =>
        Entry.HostPatterns.Any(pattern => pattern.Contains(query, StringComparison.OrdinalIgnoreCase)) ||
        Entry.KeyType.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        Entry.KeyData.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        Fingerprint.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        MarkerDisplay.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        (Entry.Comment?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
        (Entry.Marker?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false);
}

/// <summary>Known hosts page: inspect trusted/changed/revoked key records and remove them.</summary>
public sealed partial class KnownHostsPageViewModel : PageViewModel
{
    private readonly KnownHostsStore _store;

    public KnownHostsPageViewModel(KnownHostsStore store)
    {
        _store = store;
        ReloadList();
    }

    public string KnownHostsPath => _store.Path;
    public override string Title => Localization.TCurrent("i18n.vm.known_hosts.title");
    public override string Subtitle => Localization.TCurrent("i18n.vm.known_hosts.subtitle");
    public ObservableCollection<KnownHostEntryItem> Entries { get; } = [];
    public ObservableCollection<KnownHostEntryItem> FilteredEntries { get; } = [];

    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private KnownHostEntryItem? _selectedEntry;
    [ObservableProperty] private bool _isDeleteConfirming;
    [ObservableProperty] private string _deleteConfirmText = string.Empty;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private string _errorMessage = string.Empty;

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);
    public bool HasStatus => !string.IsNullOrEmpty(StatusMessage);
    public bool HasSelection => SelectedEntry is not null;
    public bool HasEntries => FilteredEntries.Count > 0;
    public string EmptyListText => Entries.Count == 0
        ? Localization.TCurrent("i18n.vm.known_hosts.empty_no_trust")
        : Localization.TCurrent("i18n.vm.known_hosts.empty_no_match");

    partial void OnErrorMessageChanged(string value) => OnPropertyChanged(nameof(HasError));
    partial void OnStatusMessageChanged(string value) => OnPropertyChanged(nameof(HasStatus));

    partial void OnSearchQueryChanged(string value) => ApplyFilter();

    partial void OnSelectedEntryChanged(KnownHostEntryItem? value)
    {
        IsDeleteConfirming = false;
        OnPropertyChanged(nameof(HasSelection));
    }

    [RelayCommand]
    private void Refresh()
    {
        StatusMessage = string.Empty;
        ReloadList();
    }

    [RelayCommand]
    private void RequestDelete()
    {
        if (SelectedEntry is null) return;
        DeleteConfirmText = Localization.FormatCurrent(
            "i18n.vm.known_hosts.delete_confirm_format",
            SelectedEntry.HostsDisplay,
            SelectedEntry.KeyType);
        IsDeleteConfirming = true;
    }

    [RelayCommand]
    private void CancelDelete() => IsDeleteConfirming = false;

    [RelayCommand]
    private void ConfirmDelete()
    {
        var selected = SelectedEntry;
        if (selected is null) return;
        try
        {
            var removed = _store.RemoveEntry(selected.Entry);
            IsDeleteConfirming = false;
            ReloadList();
            StatusMessage = removed
                ? Localization.FormatCurrent("i18n.vm.known_hosts.deleted_status_format", selected.HostsDisplay)
                : Localization.TCurrent("i18n.vm.known_hosts.record_changed_status");
        }
        catch (SshConnectionException ex)
        {
            IsDeleteConfirming = false;
            ErrorMessage = Localization.FormatCurrent("i18n.vm.known_hosts.delete_failed_format", ex.Message);
        }
    }

    private void ReloadList()
    {
        IReadOnlyList<KnownHostEntry> entries;
        try
        {
            entries = _store.List();
            ErrorMessage = string.Empty;
        }
        catch (SshConnectionException ex)
        {
            entries = [];
            ErrorMessage = Localization.FormatCurrent("i18n.vm.known_hosts.read_failed_format", ex.Message);
        }
        SelectedEntry = null;
        IsDeleteConfirming = false;
        Entries.Clear();
        foreach (var entry in entries) Entries.Add(new KnownHostEntryItem(entry));
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var query = SearchQuery.Trim();
        FilteredEntries.Clear();
        foreach (var item in Entries)
        {
            if (query.Length == 0 || item.Matches(query))
                FilteredEntries.Add(item);
        }
        if (SelectedEntry is not null && !FilteredEntries.Contains(SelectedEntry))
            SelectedEntry = null;
        OnPropertyChanged(nameof(HasEntries));
        OnPropertyChanged(nameof(EmptyListText));
    }
}
