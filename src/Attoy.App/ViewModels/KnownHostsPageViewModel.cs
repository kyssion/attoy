using System.Collections.ObjectModel;
using Attoy.Protocols.Ssh;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Attoy.App.ViewModels;

public sealed record KnownHostEntryItem(KnownHostEntry Entry)
{
    public string HostsDisplay => string.Join(", ", Entry.HostPatterns);
    public string MarkerDisplay => Entry.Marker switch
    {
        "@revoked" => "已撤销",
        "@cert-authority" => "证书颁发机构",
        null => "已信任",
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
            if (Entry.Hashed) flags.Add("哈希主机名");
            if (Entry.HostPatterns.Any(pattern => pattern.Contains('*') || pattern.Contains('?'))) flags.Add("通配符");
            if (Entry.HostPatterns.Any(pattern => pattern.StartsWith('!'))) flags.Add("包含否定模式");
            flags.Add($"第 {Entry.LineNumber} 行");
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
    public override string Title => "已知主机";
    public override string Subtitle => "查看指纹并管理本机 known_hosts 中的主机密钥。";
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
        ? "还没有信任的主机密钥。通过 SSH 连接并确认主机密钥后会出现在这里。"
        : "没有匹配的主机密钥记录。";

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
        DeleteConfirmText = $"确认删除主机密钥「{SelectedEntry.HostsDisplay}」（{SelectedEntry.KeyType}）？删除后下次连接会重新要求确认主机密钥。";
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
                ? $"已删除 {selected.HostsDisplay} 的主机密钥记录。"
                : "记录已不存在或文件已变化，已刷新列表。";
        }
        catch (SshConnectionException ex)
        {
            IsDeleteConfirming = false;
            ErrorMessage = "删除主机密钥失败：" + ex.Message;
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
            ErrorMessage = "读取 known_hosts 失败：" + ex.Message;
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
