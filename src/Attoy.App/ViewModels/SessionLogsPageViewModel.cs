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
    public string KindBadge => Entry.Kind == "ssh" ? "SSH" : "本地";
    public string Subtitle => Entry.Kind == "ssh"
        ? $"{(string.IsNullOrEmpty(Entry.User) ? "" : Entry.User + "@")}{Entry.Address}"
        : "本地终端";
    public string TimeText => Entry.StartedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
    public string StateText => Entry.EndedAt is null ? "进行中 / 未正常结束" : "已结束";
    public string DurationText => Entry.DurationMs <= 0 ? "-" : FormatDuration(Entry.DurationMs);
    public string DetailLine => $"{Subtitle} · {StateText} · 时长 {DurationText}" +
        (Entry.InputCount > 0 ? $" · 输入 {Entry.InputCount} 条" : string.Empty) +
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

    public override string Title => "会话日志";
    public override string Subtitle => "本机会话审计与输入时间线（独立 SQLite，不参与同步/备份）。";
    public IReadOnlyList<SessionLogFilterOption> KindFilterOptions { get; } =
    [
        new("all", "全部类型"),
        new("ssh", "SSH"),
        new("local", "本地"),
    ];
    public IReadOnlyList<SessionLogFilterOption> StateFilterOptions { get; } =
    [
        new("all", "全部状态"),
        new("ended", "已结束"),
        new("open", "进行中 / 未正常结束"),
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
    [ObservableProperty] private string _emptyText = "还没有会话日志。打开终端或 SSH 会话后会自动记录。";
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
            StatusMessage = "读取会话日志失败：" + ex.Message;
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
            StatusMessage = $"已导出 {entries.Count} 条会话日志（JSON）：{path}";
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            StatusMessage = "导出会话日志失败：" + ex.Message;
            return false;
        }
    }

    public bool ExportCsv(string path)
    {
        try
        {
            var entries = Entries.Select(item => item.Entry).ToList();
            File.WriteAllText(path, SessionLogExport.ExportCsv(entries));
            StatusMessage = $"已导出 {entries.Count} 条会话日志（CSV）：{path}";
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            StatusMessage = "导出会话日志失败：" + ex.Message;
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
            StatusMessage = "读取输入时间线失败：" + ex.Message;
        }
    }

    [RelayCommand]
    private void RefreshEntries() => Refresh();

    [RelayCommand]
    private void RequestClear()
    {
        IsClearConfirming = true;
        StatusMessage = "确认清空全部本机会话日志（包括输入时间线）？";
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
            StatusMessage = "已清空本机会话日志。";
        }
        catch (Exception ex)
        {
            StatusMessage = "清空失败：" + ex.Message;
            IsClearConfirming = false;
        }
    }
}
