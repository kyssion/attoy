using System.Collections.ObjectModel;
using Attoy.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Attoy.App.ViewModels;

public enum TransferDirection
{
    Upload,
    Download,
}

public enum TransferState
{
    Waiting,
    Running,
    Completed,
    Failed,
    Cancelled,
    Skipped,
    Paused,
}

public enum TransferConflictPolicy
{
    Replace,
    Skip,
    KeepBoth,
}

public sealed partial class TransferItem : ObservableObject
{
    public required TransferDirection Direction { get; init; }
    public required string Name { get; init; }
    public required string SourcePath { get; init; }
    [ObservableProperty] private string _targetPath = string.Empty;
    [ObservableProperty] private long _totalBytes;
    [ObservableProperty] private long _transferredBytes;
    [ObservableProperty] private TransferState _state = TransferState.Waiting;
    [ObservableProperty] private string _errorMessage = string.Empty;
    [ObservableProperty] private string _statusDetail = "等待中";

    internal IFileBackend? SourceBackend { get; set; }
    internal IFileBackend? TargetBackend { get; set; }
    internal CancellationTokenSource Cts { get; set; } = new();

    public double Progress => TotalBytes > 0
        ? Math.Clamp((double)TransferredBytes / TotalBytes, 0, 1)
        : State == TransferState.Completed ? 1 : 0;

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);
    public bool IsActive => State is TransferState.Waiting or TransferState.Running;
    public bool CanCancel => IsActive;
    public bool CanPause => IsActive;
    public bool CanResume => State == TransferState.Paused;
    public bool CanRetry => State is TransferState.Failed or TransferState.Cancelled;
    internal bool PauseRequested { get; set; }
    public string DirectionText => Direction == TransferDirection.Upload ? "上传" : "下载";
    public string SizeText => TotalBytes > 0 ? $"{Math.Min(TransferredBytes, TotalBytes)} / {TotalBytes} B" : "";
    public string StateText => State switch
    {
        TransferState.Waiting => "等待",
        TransferState.Running => "传输中",
        TransferState.Completed => "完成",
        TransferState.Failed => "失败",
        TransferState.Cancelled => "已取消",
        TransferState.Skipped => "已跳过",
        TransferState.Paused => "已暂停",
        _ => "",
    };

    partial void OnTransferredBytesChanged(long value)
    {
        OnPropertyChanged(nameof(Progress));
        OnPropertyChanged(nameof(SizeText));
    }

    partial void OnTotalBytesChanged(long value)
    {
        OnPropertyChanged(nameof(Progress));
        OnPropertyChanged(nameof(SizeText));
    }

    partial void OnErrorMessageChanged(string value) => OnPropertyChanged(nameof(HasError));

    partial void OnStateChanged(TransferState value)
    {
        OnPropertyChanged(nameof(Progress));
        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(CanCancel));
        OnPropertyChanged(nameof(CanPause));
        OnPropertyChanged(nameof(CanResume));
        OnPropertyChanged(nameof(CanRetry));
        OnPropertyChanged(nameof(StateText));
    }
}

/// <summary>
/// Transfer queue with bounded parallelism, conflict policy, progress, cancellation and retry.
/// Uploads/downloads use atomic temp files in the backend implementations.
/// </summary>
public sealed partial class TransferQueueViewModel : ObservableObject
{
    private readonly SynchronizationContext? _ui = SynchronizationContext.Current;
    private readonly object _gate = new();
    private int _running;

    public ObservableCollection<TransferItem> Items { get; } = [];
    [ObservableProperty] private int _parallelism = 2;
    [ObservableProperty] private TransferConflictPolicy _conflictPolicy = TransferConflictPolicy.KeepBoth;

    public bool HasItems => Items.Count > 0;
    public int ActiveCount => Items.Count(item => item.IsActive);

    public TransferItem Enqueue(
        TransferDirection direction,
        IFileBackend sourceBackend,
        IFileBackend targetBackend,
        string sourcePath,
        string targetPath,
        long totalBytes)
    {
        var name = sourcePath.Replace('\\', '/');
        var slash = name.LastIndexOf('/');
        if (slash >= 0) name = name[(slash + 1)..];
        var item = new TransferItem
        {
            Direction = direction,
            Name = name,
            SourcePath = sourcePath,
            TargetPath = targetPath,
            TotalBytes = totalBytes,
            SourceBackend = sourceBackend,
            TargetBackend = targetBackend,
        };
        Items.Add(item);
        OnPropertyChanged(nameof(HasItems));
        OnPropertyChanged(nameof(ActiveCount));
        _ = RunAsync(item);
        return item;
    }

    public void Cancel(TransferItem item)
    {
        try { item.Cts.Cancel(); } catch (ObjectDisposedException) { }
    }

    public void CancelAll()
    {
        foreach (var item in Items.ToList()) Cancel(item);
    }

    public void Pause(TransferItem item)
    {
        if (!item.CanPause) return;
        item.PauseRequested = true;
        Cancel(item);
    }

    public bool Resume(TransferItem item)
    {
        if (!item.CanResume || item.SourceBackend is null || item.TargetBackend is null) return false;
        item.PauseRequested = false;
        item.Cts.Dispose();
        item.Cts = new CancellationTokenSource();
        item.ErrorMessage = string.Empty;
        item.StatusDetail = "等待中";
        item.State = TransferState.Waiting;
        _ = RunAsync(item);
        return true;
    }

    public bool Retry(TransferItem item)
    {
        if (!item.CanRetry || item.SourceBackend is null || item.TargetBackend is null) return false;
        item.PauseRequested = false;
        item.Cts.Dispose();
        item.Cts = new CancellationTokenSource();
        item.ErrorMessage = string.Empty;
        item.StatusDetail = "等待中";
        item.TransferredBytes = 0;
        item.State = TransferState.Waiting;
        _ = RunAsync(item);
        return true;
    }

    public void ClearFinished()
    {
        foreach (var item in Items.Where(item => !item.IsActive).ToList())
            Items.Remove(item);
        OnPropertyChanged(nameof(HasItems));
        OnPropertyChanged(nameof(ActiveCount));
    }

    public async Task WaitForIdleAsync(TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(30));
        while (Items.Any(item => item.IsActive))
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("transfer queue did not become idle");
            await Task.Delay(10);
        }
    }

    private async Task RunAsync(TransferItem item)
    {
        var source = item.SourceBackend!;
        var target = item.TargetBackend!;
        var token = item.Cts.Token;
        try
        {
            while (true)
            {
                if (token.IsCancellationRequested) throw new OperationCanceledException(token);
                lock (_gate)
                {
                    if (_running < Math.Max(1, Parallelism))
                    {
                        _running++;
                        break;
                    }
                }
                await Task.Delay(8, token);
            }
            Post(() =>
            {
                item.State = TransferState.Running;
                item.StatusDetail = "传输中";
                OnPropertyChanged(nameof(ActiveCount));
            });
            var finalTarget = await ResolveConflictAsync(item, target, token);
            if (finalTarget is null)
            {
                Post(() =>
                {
                    item.State = TransferState.Skipped;
                    item.StatusDetail = "目标已存在，已跳过";
                });
                return;
            }
            Post(() => item.TargetPath = finalTarget);
            var parent = target.Parent(finalTarget);
            if (parent != finalTarget && parent is not ("." or "/"))
                await target.CreateDirectoryAsync(parent, token);
            void OnProgress(long position)
            {
                var value = item.TotalBytes > 0 ? Math.Min(position, item.TotalBytes) : position;
                Post(() => item.TransferredBytes = value);
            }
            var partialPath = finalTarget + ".attoy-part";
            if (item.Direction == TransferDirection.Upload)
                await target.UploadResumableAsync(item.SourcePath, finalTarget, partialPath, OnProgress, token);
            else
                await source.DownloadResumableAsync(item.SourcePath, finalTarget, partialPath, OnProgress, token);
            Post(() =>
            {
                if (item.TotalBytes > 0) item.TransferredBytes = item.TotalBytes;
                item.State = TransferState.Completed;
                item.StatusDetail = "完成";
            });
        }
        catch (OperationCanceledException)
        {
            Post(() =>
            {
                if (item.PauseRequested)
                {
                    item.State = TransferState.Paused;
                    item.StatusDetail = "已暂停（保留临时文件，可继续断点续传）";
                }
                else
                {
                    item.State = TransferState.Cancelled;
                    item.StatusDetail = "已取消";
                }
            });
        }
        catch (Exception ex)
        {
            Post(() =>
            {
                item.State = TransferState.Failed;
                item.ErrorMessage = ex.Message;
                item.StatusDetail = "失败";
            });
        }
        finally
        {
            lock (_gate) _running--;
            Post(() => OnPropertyChanged(nameof(ActiveCount)));
        }
    }

    private async Task<string?> ResolveConflictAsync(TransferItem item, IFileBackend target, CancellationToken token)
    {
        var targetPath = item.TargetPath;
        if (!await target.ExistsAsync(targetPath, token)) return targetPath;
        if (ConflictPolicy == TransferConflictPolicy.Skip) return null;
        if (ConflictPolicy == TransferConflictPolicy.Replace) return targetPath;
        var parent = target.Parent(targetPath);
        var name = targetPath.Replace('\\', '/');
        var slash = name.LastIndexOf('/');
        if (slash >= 0) name = name[(slash + 1)..];
        var dot = name.LastIndexOf('.');
        var stem = dot > 0 ? name[..dot] : name;
        var extension = dot > 0 ? name[dot..] : string.Empty;
        for (var i = 1; i < 10_000; i++)
        {
            var candidate = target.Combine(parent, $"{stem} ({i}){extension}");
            if (!await target.ExistsAsync(candidate, token)) return candidate;
        }
        throw new IOException("无法生成不冲突的目标文件名");
    }

    private void Post(Action action)
    {
        if (_ui is null || SynchronizationContext.Current == _ui) action();
        else _ui.Post(_ => action(), null);
    }
}
