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
            new("all", "全部"),
            new("active", "进行中/暂停"),
            new("finished", "已结束"),
            new("failed", "失败"),
        ];
        _selectedFilter = Filters[0];
        _queue.Items.CollectionChanged += OnItemsChanged;
        _queue.HistoryStore.Changed += OnHistoryChanged;
        WireItems();
        Rebuild();
        ReloadHistory();
    }

    public TransferQueueViewModel Queue => _queue;
    public IReadOnlyList<TransferFilterOption> Filters { get; }
    public ObservableCollection<TransferItem> VisibleItems { get; } = [];
    public ObservableCollection<TransferHistoryEntry> HistoryItems { get; } = [];
    public event Action<TransferHistoryEntry>? LocateRequested;
    [ObservableProperty] private TransferFilterOption _selectedFilter;
    [ObservableProperty] private string _statusMessage = string.Empty;

    public bool HasHistory => HistoryItems.Count > 0;
    public int HistoryCount => HistoryItems.Count;
    public string HistorySummary => $"共 {HistoryCount} 条历史记录 · 本地保存（最多 {TransferHistoryStore.MaxEntries} 条）";
    public string EmptyHistoryText => "暂无历史记录。完成、失败或取消的传输会保存在这里。";

    public bool HasStatus => !string.IsNullOrWhiteSpace(StatusMessage);
    public bool HasItems => _queue.Items.Count > 0;
    public bool HasVisibleItems => VisibleItems.Count > 0;
    public int TotalCount => _queue.Items.Count;
    public int ActiveCount => _queue.Items.Count(item => item.IsPausedOrActive);
    public int FailedCount => _queue.Items.Count(item => item.State == TransferState.Failed);
    public int FinishedCount => _queue.Items.Count(item => !item.IsPausedOrActive && item.State != TransferState.Failed);
    public bool HasFailed => FailedCount > 0;
    public bool CanClearFinished => _queue.Items.Any(item => !item.IsActive);
    public string Summary => $"共 {TotalCount} 项 · 进行中/暂停 {ActiveCount} · 失败 {FailedCount} · 已结束 {FinishedCount}";
    public string SpeedSummary
    {
        get
        {
            var speed = _queue.Items.Where(item => item.State == TransferState.Running).Sum(item => item.BytesPerSecond);
            return speed > 0 ? $"总速度 {TransferItem.FormatRate(speed)}" : string.Empty;
        }
    }
    public bool HasSpeedSummary => !string.IsNullOrWhiteSpace(SpeedSummary);
    public string EmptyText => HasItems ? "当前筛选条件下没有传输任务。" : "暂无传输任务。从文件面板上传/下载后会显示在这里。";

    partial void OnStatusMessageChanged(string value) => OnPropertyChanged(nameof(HasStatus));
    partial void OnSelectedFilterChanged(TransferFilterOption value) => Rebuild();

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
        OnPropertyChanged(nameof(HasHistory));
        OnPropertyChanged(nameof(HistoryCount));
        OnPropertyChanged(nameof(HistorySummary));
        OnPropertyChanged(nameof(EmptyHistoryText));
    }

    public void RemoveHistory(TransferHistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        StatusMessage = _queue.HistoryStore.Remove(entry.Id)
            ? $"已移除历史记录：{entry.Name}"
            : "历史记录不存在或已移除。";
    }

    [RelayCommand]
    private void ClearHistory()
    {
        var count = HistoryItems.Count;
        if (count == 0)
        {
            StatusMessage = "没有历史记录可清空。";
            return;
        }
        _queue.HistoryStore.Clear();
        StatusMessage = $"已清空 {count} 条传输历史。";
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
        StatusMessage = count > 0 ? $"已重试 {count} 个失败任务。" : "没有可重试的失败任务。";
    }

    [RelayCommand]
    private void ClearFinished()
    {
        var count = _queue.Items.Count(item => !item.IsActive);
        _queue.ClearFinished();
        StatusMessage = count > 0 ? $"已清理 {count} 条已结束记录。" : "没有已结束的传输记录。";
    }

    [RelayCommand]
    private void CancelAll()
    {
        if (_queue.ActiveCount == 0)
        {
            StatusMessage = "没有进行中的传输。";
            return;
        }
        _queue.CancelAll();
        StatusMessage = "已请求取消全部进行中的传输。";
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
