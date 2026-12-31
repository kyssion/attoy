using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using Attoy.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Attoy.App.ViewModels;

public sealed record TransferFilterOption(string Value, string Label);

/// <summary>Dedicated transfer center view over the shared queue with filtering and batch actions.</summary>
public sealed partial class TransferCenterViewModel : ObservableObject, IDisposable
{
    private readonly TransferQueueViewModel _queue;
    private readonly HashSet<TransferItem> _wired = [];
    private bool _disposed;

    public TransferCenterViewModel(TransferQueueViewModel queue)
    {
        _queue = queue ?? throw new ArgumentNullException(nameof(queue));
        Filters =
        [
            new("all", Localization.TCurrent("i18n.page_vm.transfer.filter_all")),
            new("active", Localization.TCurrent("i18n.page_vm.transfer.filter_active")),
            new("finished", Localization.TCurrent("i18n.page_vm.transfer.filter_finished")),
            new("failed", Localization.TCurrent("i18n.page_vm.transfer.filter_failed")),
        ];
        _selectedFilter = Filters[0];
        HistoryFilters =
        [
            new("all", Localization.TCurrent("i18n.page_vm.transfer.filter_all")),
            new("completed", Localization.TCurrent("i18n.page_vm.transfer.history_filter_completed")),
            new("failed", Localization.TCurrent("i18n.page_vm.transfer.filter_failed")),
            new("cancelled", Localization.TCurrent("i18n.page_vm.transfer.history_filter_cancelled")),
            new("skipped", Localization.TCurrent("i18n.page_vm.transfer.history_filter_skipped")),
        ];
        _selectedHistoryFilter = HistoryFilters[0];
        _queue.Items.CollectionChanged += OnItemsChanged;
        _queue.HistoryStore.Changed += OnHistoryChanged;
        WireItems();
        Rebuild();
        ReloadHistory();
    }

    public TransferQueueViewModel Queue => _queue;
    public IReadOnlyList<TransferFilterOption> Filters { get; }
    public IReadOnlyList<TransferFilterOption> HistoryFilters { get; }
    public ObservableCollection<TransferItem> VisibleItems { get; } = [];
    public ObservableCollection<TransferHistoryEntry> HistoryItems { get; } = [];
    public ObservableCollection<TransferHistoryEntry> VisibleHistoryItems { get; } = [];
    public event Action<TransferHistoryEntry>? LocateRequested;
    public event Action<TransferHistoryEntry>? RetryHistoryRequested;
    [ObservableProperty] private TransferFilterOption _selectedFilter;
    [ObservableProperty] private TransferFilterOption _selectedHistoryFilter;
    [ObservableProperty] private string _historyQuery = string.Empty;
    [ObservableProperty] private string _statusMessage = string.Empty;

    public bool HasHistory => HistoryItems.Count > 0;
    public bool HasVisibleHistory => VisibleHistoryItems.Count > 0;
    public bool CanExportVisibleHistory => VisibleHistoryItems.Count > 0;
    public int VisibleFailedHistoryCount => VisibleHistoryItems.Count(entry => entry.State == TransferState.Failed);
    public bool HasVisibleFailedHistory => VisibleFailedHistoryCount > 0;
    public int HistoryCount => HistoryItems.Count;
    public int VisibleHistoryCount => VisibleHistoryItems.Count;
    public string HistorySummary => Localization.FormatCurrent("i18n.page_vm.transfer.history_summary_format", HistoryCount, VisibleHistoryCount, TransferHistoryStore.MaxEntries);
    public string EmptyHistoryText => HistoryItems.Count > 0
        ? Localization.TCurrent("i18n.page_vm.transfer.empty_history_filtered")
        : Localization.TCurrent("i18n.page_vm.transfer.empty_history");

    public bool HasStatus => !string.IsNullOrWhiteSpace(StatusMessage);
    public bool HasItems => _queue.Items.Count > 0;
    public bool HasVisibleItems => VisibleItems.Count > 0;
    public int TotalCount => _queue.Items.Count;
    public int ActiveCount => _queue.Items.Count(item => item.IsPausedOrActive);
    public int FailedCount => _queue.Items.Count(item => item.State == TransferState.Failed);
    public int FinishedCount => _queue.Items.Count(item => !item.IsPausedOrActive && item.State != TransferState.Failed);
    public bool HasFailed => FailedCount > 0;
    public bool CanClearFinished => _queue.Items.Any(item => !item.IsActive);
    public string Summary => Localization.FormatCurrent("i18n.page_vm.transfer.summary_format", TotalCount, ActiveCount, FailedCount, FinishedCount);
    public string SpeedSummary
    {
        get
        {
            var speed = _queue.Items.Where(item => item.State == TransferState.Running).Sum(item => item.BytesPerSecond);
            return speed > 0 ? Localization.FormatCurrent("i18n.page_vm.transfer.speed_summary_format", TransferItem.FormatRate(speed)) : string.Empty;
        }
    }
    public bool HasSpeedSummary => !string.IsNullOrWhiteSpace(SpeedSummary);
    public string EmptyText => HasItems
        ? Localization.TCurrent("i18n.page_vm.transfer.empty_items_filtered")
        : Localization.TCurrent("i18n.page_vm.transfer.empty_items");

    partial void OnStatusMessageChanged(string value) => OnPropertyChanged(nameof(HasStatus));
    partial void OnSelectedFilterChanged(TransferFilterOption value) => Rebuild();
    partial void OnSelectedHistoryFilterChanged(TransferFilterOption value) => RebuildHistory();
    partial void OnHistoryQueryChanged(string value) => RebuildHistory();

    private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        WireItems();
        Rebuild();
    }

    private void OnHistoryChanged() => ReloadHistory();

    private void ReloadHistory()
    {
        HistoryItems.Clear();
        foreach (var entry in _queue.HistoryStore.List()) HistoryItems.Add(entry);
        RebuildHistory();
        OnPropertyChanged(nameof(HasHistory));
        OnPropertyChanged(nameof(HistoryCount));
        OnPropertyChanged(nameof(EmptyHistoryText));
    }

    private bool MatchesHistory(TransferHistoryEntry entry)
    {
        var state = SelectedHistoryFilter?.Value switch
        {
            "completed" => entry.State == TransferState.Completed,
            "failed" => entry.State == TransferState.Failed,
            "cancelled" => entry.State == TransferState.Cancelled,
            "skipped" => entry.State == TransferState.Skipped,
            _ => true,
        };
        if (!state) return false;
        var query = (HistoryQuery ?? string.Empty).Trim();
        if (query.Length == 0) return true;
        return entry.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
               entry.SourcePath.Contains(query, StringComparison.OrdinalIgnoreCase) ||
               entry.TargetPath.Contains(query, StringComparison.OrdinalIgnoreCase) ||
               entry.ErrorMessage.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private void RebuildHistory()
    {
        VisibleHistoryItems.Clear();
        foreach (var entry in HistoryItems.Where(MatchesHistory)) VisibleHistoryItems.Add(entry);
        OnPropertyChanged(nameof(HasVisibleHistory));
        OnPropertyChanged(nameof(CanExportVisibleHistory));
        OnPropertyChanged(nameof(VisibleFailedHistoryCount));
        OnPropertyChanged(nameof(HasVisibleFailedHistory));
        OnPropertyChanged(nameof(VisibleHistoryCount));
        OnPropertyChanged(nameof(HistorySummary));
        OnPropertyChanged(nameof(EmptyHistoryText));
    }

    public void RetryHistory(TransferHistoryEntry entry)
    {
        if (entry is null) return;
        RetryHistoryRequested?.Invoke(entry);
    }

    public async Task<bool> ExportVisibleHistoryAsync(string path)
    {
        if (VisibleHistoryItems.Count == 0)
        {
            StatusMessage = Localization.TCurrent("i18n.page_vm.transfer.error_no_exportable_history");
            return false;
        }
        try
        {
            var entries = VisibleHistoryItems.ToList();
            await TransferHistoryExporter.WriteAsync(path, entries);
            StatusMessage = Localization.FormatCurrent("i18n.page_vm.transfer.status_history_exported_format", entries.Count, path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            StatusMessage = Localization.TCurrent("i18n.page_vm.transfer.error_export_history_failed_prefix") + ex.Message;
            return false;
        }
    }

    public int RetryVisibleFailedHistory()
    {
        var entries = VisibleHistoryItems.Where(entry => entry.State == TransferState.Failed).ToList();
        if (entries.Count == 0)
        {
            StatusMessage = Localization.TCurrent("i18n.page_vm.transfer.error_no_retryable_history");
            return 0;
        }
        foreach (var entry in entries) RetryHistoryRequested?.Invoke(entry);
        StatusMessage = Localization.FormatCurrent("i18n.page_vm.transfer.status_history_retry_requested_format", entries.Count);
        return entries.Count;
    }

    [RelayCommand]
    private void RetryFailedHistory() => RetryVisibleFailedHistory();

    public void RemoveHistory(TransferHistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        StatusMessage = _queue.HistoryStore.Remove(entry.Id)
            ? Localization.FormatCurrent("i18n.page_vm.transfer.status_history_removed_format", entry.Name)
            : Localization.TCurrent("i18n.page_vm.transfer.error_history_missing");
    }

    [RelayCommand]
    private void ClearHistory()
    {
        var count = HistoryItems.Count;
        if (count == 0)
        {
            StatusMessage = Localization.TCurrent("i18n.page_vm.transfer.error_history_empty");
            return;
        }
        _queue.HistoryStore.Clear();
        StatusMessage = Localization.FormatCurrent("i18n.page_vm.transfer.status_history_cleared_format", count);
    }

    public void LocateHistory(TransferHistoryEntry entry)
    {
        if (entry is null) return;
        LocateRequested?.Invoke(entry);
    }

    private void WireItems()
    {
        foreach (var removed in _wired.Where(item => !_queue.Items.Contains(item)).ToList())
        {
            removed.PropertyChanged -= OnItemPropertyChanged;
            _wired.Remove(removed);
        }
        foreach (var item in _queue.Items)
        {
            if (_wired.Add(item)) item.PropertyChanged += OnItemPropertyChanged;
        }
    }

    private void OnItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TransferItem.State) or nameof(TransferItem.FinishedAt)
            or nameof(TransferItem.ErrorMessage) or nameof(TransferItem.TotalBytes))
            Rebuild();
        else
            NotifySummary();
    }

    private bool Matches(TransferItem item) => SelectedFilter?.Value switch
    {
        "active" => item.IsPausedOrActive,
        "finished" => item.State is TransferState.Completed or TransferState.Skipped or TransferState.Cancelled,
        "failed" => item.State == TransferState.Failed,
        _ => true,
    };

    private void Rebuild()
    {
        VisibleItems.Clear();
        foreach (var item in _queue.Items.Where(Matches)) VisibleItems.Add(item);
        OnPropertyChanged(nameof(HasVisibleItems));
        OnPropertyChanged(nameof(EmptyText));
        NotifySummary();
    }

    private void NotifySummary()
    {
        OnPropertyChanged(nameof(HasItems));
        OnPropertyChanged(nameof(TotalCount));
        OnPropertyChanged(nameof(ActiveCount));
        OnPropertyChanged(nameof(FailedCount));
        OnPropertyChanged(nameof(FinishedCount));
        OnPropertyChanged(nameof(HasFailed));
        OnPropertyChanged(nameof(CanClearFinished));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(SpeedSummary));
        OnPropertyChanged(nameof(HasSpeedSummary));
    }

    public void Pause(TransferItem item) => _queue.Pause(item);
    public void Cancel(TransferItem item) => _queue.Cancel(item);
    public bool Resume(TransferItem item) => _queue.Resume(item);
    public bool Retry(TransferItem item) => _queue.Retry(item);

    [RelayCommand]
    private void RetryFailed()
    {
        var count = _queue.RetryFailed();
        StatusMessage = count > 0
            ? Localization.FormatCurrent("i18n.page_vm.transfer.status_failed_retried_format", count)
            : Localization.TCurrent("i18n.page_vm.transfer.error_no_failed_tasks");
    }

    [RelayCommand]
    private void ClearFinished()
    {
        var count = _queue.Items.Count(item => !item.IsActive);
        _queue.ClearFinished();
        StatusMessage = count > 0
            ? Localization.FormatCurrent("i18n.page_vm.transfer.status_finished_cleared_format", count)
            : Localization.TCurrent("i18n.page_vm.transfer.error_no_finished_transfers");
    }

    [RelayCommand]
    private void CancelAll()
    {
        if (_queue.ActiveCount == 0)
        {
            StatusMessage = Localization.TCurrent("i18n.page_vm.transfer.error_no_active_transfers");
            return;
        }
        _queue.CancelAll();
        StatusMessage = Localization.TCurrent("i18n.page_vm.transfer.status_cancel_all_requested");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _queue.Items.CollectionChanged -= OnItemsChanged;
        _queue.HistoryStore.Changed -= OnHistoryChanged;
        foreach (var item in _wired) item.PropertyChanged -= OnItemPropertyChanged;
        _wired.Clear();
    }
}
