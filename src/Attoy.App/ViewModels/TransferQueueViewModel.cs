using System.Collections.ObjectModel;
using System.Diagnostics;
using Attoy.App.Services;
using Attoy.Remote;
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
    public bool IsFolder { get; init; }
    [ObservableProperty] private string _targetPath = string.Empty;
    [ObservableProperty] private long _totalBytes;
    [ObservableProperty] private long _transferredBytes;
    [ObservableProperty] private TransferState _state = TransferState.Waiting;
    [ObservableProperty] private string _errorMessage = string.Empty;
    [ObservableProperty] private string _statusDetail = Localization.TCurrent("i18n.page_vm.transfer.detail_waiting");
    [ObservableProperty] private double _bytesPerSecond;
    [ObservableProperty] private double _etaSeconds;
    [ObservableProperty] private DateTimeOffset? _startedAt;
    [ObservableProperty] private DateTimeOffset? _finishedAt;
    [ObservableProperty] private int _fileCount;
    [ObservableProperty] private int _completedFiles;
    [ObservableProperty] private string _archiveStage = string.Empty;

    internal IFileBackend? SourceBackend { get; set; }
    internal IFileBackend? TargetBackend { get; set; }
    internal CancellationTokenSource Cts { get; set; } = new();
    internal FolderTransferScanResult? FolderScan { get; init; }
    internal IRemoteCommandExecutor? RemoteExecutor { get; init; }
    internal bool CompressFolder { get; init; }
    public TransferConflictPolicy? ConflictPolicyOverride { get; init; }

    public double Progress => TotalBytes > 0
        ? Math.Clamp((double)TransferredBytes / TotalBytes, 0, 1)
        : IsFolder && FileCount > 0
            ? Math.Clamp((double)CompletedFiles / FileCount, 0, 1)
            : State == TransferState.Completed ? 1 : 0;

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);
    public bool HasFileCount => IsFolder && FileCount > 0;
    public string FileCountText => HasFileCount ? Localization.FormatCurrent("i18n.page_vm.transfer.file_count_format", CompletedFiles, FileCount) : string.Empty;
    public bool IsActive => State is TransferState.Waiting or TransferState.Running;
    public bool IsPausedOrActive => State is TransferState.Waiting or TransferState.Running or TransferState.Paused;
    public bool CanCancel => IsActive;
    public bool CanPause => IsActive;
    public bool CanResume => State == TransferState.Paused;
    public bool CanRetry => State is TransferState.Failed or TransferState.Cancelled;
    internal bool PauseRequested { get; set; }
    public string DirectionText => Direction == TransferDirection.Upload
        ? Localization.TCurrent("i18n.page_vm.transfer.direction_upload")
        : Localization.TCurrent("i18n.page_vm.transfer.direction_download");
    public long RemainingBytes => TotalBytes > 0 ? Math.Max(0, TotalBytes - Math.Min(TransferredBytes, TotalBytes)) : 0;
    public string SizeText => TotalBytes > 0
        ? $"{FormatBytes(Math.Min(TransferredBytes, TotalBytes))} / {FormatBytes(TotalBytes)}"
        : string.IsNullOrEmpty(StatusDetail) ? string.Empty : StatusDetail;
    public string ProgressText => TotalBytes > 0 || (IsFolder && FileCount > 0)
        ? $"{Progress * 100:0.#}%"
        : State == TransferState.Completed ? "100%" : string.Empty;
    public string SpeedText => State == TransferState.Running && BytesPerSecond > 0
        ? Localization.FormatCurrent("i18n.page_vm.transfer.speed_format", FormatRate(BytesPerSecond))
        : string.Empty;
    public string EtaText => State == TransferState.Running && EtaSeconds > 0.05
        ? Localization.FormatCurrent("i18n.page_vm.transfer.eta_format", FormatDuration(EtaSeconds))
        : string.Empty;
    public string StateText => State switch
    {
        TransferState.Waiting => Localization.TCurrent("i18n.page_vm.transfer.state_waiting"),
        TransferState.Running => Localization.TCurrent("i18n.page_vm.transfer.state_running"),
        TransferState.Completed => Localization.TCurrent("i18n.page_vm.transfer.state_completed"),
        TransferState.Failed => Localization.TCurrent("i18n.page_vm.transfer.state_failed"),
        TransferState.Cancelled => Localization.TCurrent("i18n.page_vm.transfer.state_cancelled"),
        TransferState.Skipped => Localization.TCurrent("i18n.page_vm.transfer.state_skipped"),
        TransferState.Paused => Localization.TCurrent("i18n.page_vm.transfer.state_paused"),
        _ => "",
    };

    public static string FormatBytes(long bytes) => bytes switch
    {
        < 0 => "0 B",
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KiB",
        < 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024):0.##} MiB",
        _ => $"{bytes / (1024.0 * 1024 * 1024):0.##} GiB",
    };

    public static string FormatRate(double bytesPerSecond) => FormatBytes((long)Math.Max(0, Math.Round(bytesPerSecond))) + "/s";

    public static string FormatDuration(double seconds) => seconds switch
    {
        < 60 => $"{Math.Max(1, Math.Ceiling(seconds)):0}s",
        < 3600 => $"{seconds / 60:0.#}m",
        _ => $"{seconds / 3600:0.#}h",
    };

    partial void OnTransferredBytesChanged(long value)
    {
        OnPropertyChanged(nameof(Progress));
        OnPropertyChanged(nameof(SizeText));
        OnPropertyChanged(nameof(ProgressText));
        OnPropertyChanged(nameof(RemainingBytes));
    }

    partial void OnTotalBytesChanged(long value)
    {
        OnPropertyChanged(nameof(Progress));
        OnPropertyChanged(nameof(SizeText));
        OnPropertyChanged(nameof(ProgressText));
        OnPropertyChanged(nameof(RemainingBytes));
    }

    partial void OnFileCountChanged(int value)
    {
        OnPropertyChanged(nameof(HasFileCount));
        OnPropertyChanged(nameof(FileCountText));
        OnPropertyChanged(nameof(Progress));
        OnPropertyChanged(nameof(ProgressText));
    }

    partial void OnCompletedFilesChanged(int value)
    {
        OnPropertyChanged(nameof(FileCountText));
        OnPropertyChanged(nameof(Progress));
        OnPropertyChanged(nameof(ProgressText));
    }

    partial void OnBytesPerSecondChanged(double value) => OnPropertyChanged(nameof(SpeedText));
    partial void OnEtaSecondsChanged(double value) => OnPropertyChanged(nameof(EtaText));
    partial void OnErrorMessageChanged(string value) => OnPropertyChanged(nameof(HasError));

    partial void OnStateChanged(TransferState value)
    {
        OnPropertyChanged(nameof(Progress));
        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(IsPausedOrActive));
        OnPropertyChanged(nameof(CanCancel));
        OnPropertyChanged(nameof(CanPause));
        OnPropertyChanged(nameof(CanResume));
        OnPropertyChanged(nameof(CanRetry));
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(SizeText));
        OnPropertyChanged(nameof(ProgressText));
        OnPropertyChanged(nameof(SpeedText));
        OnPropertyChanged(nameof(EtaText));
    }
}

/// <summary>
/// Transfer queue with bounded parallelism, conflict policy, progress, cancellation and retry.
/// Single-file transfers use atomic partial files; folder transfers aggregate recursive progress,
/// optionally compress via tar.gz and extract remotely before falling back to per-file upload.
/// </summary>
public sealed partial class TransferQueueViewModel : ObservableObject
{
    private readonly SynchronizationContext? _ui = SynchronizationContext.Current;
    private readonly object _gate = new();
    private int _running;

    public TransferQueueViewModel(TransferHistoryStore? historyStore = null) =>
        HistoryStore = historyStore ?? new TransferHistoryStore();

    public TransferHistoryStore HistoryStore { get; }
    public ObservableCollection<TransferItem> Items { get; } = [];
    [ObservableProperty] private int _parallelism = 2;
    [ObservableProperty] private TransferConflictPolicy _conflictPolicy = TransferConflictPolicy.KeepBoth;
    [ObservableProperty] private bool _preserveTimes = true;
    public event Action<TransferItem>? ItemFailed;

    public bool HasItems => Items.Count > 0;
    public int ActiveCount => Items.Count(item => item.IsActive);

    public TransferItem Enqueue(
        TransferDirection direction,
        IFileBackend sourceBackend,
        IFileBackend targetBackend,
        string sourcePath,
        string targetPath,
        long totalBytes,
        TransferConflictPolicy? conflictPolicy = null)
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
            ConflictPolicyOverride = conflictPolicy,
        };
        return AddAndStart(item);
    }

    public TransferItem EnqueueFolder(
        TransferDirection direction,
        IFileBackend sourceBackend,
        IFileBackend targetBackend,
        FolderTransferScanResult scan,
        string targetPath,
        IRemoteCommandExecutor? remoteExecutor = null,
        bool compressFolder = false,
        TransferConflictPolicy? conflictPolicy = null)
    {
        ArgumentNullException.ThrowIfNull(scan);
        var item = new TransferItem
        {
            Direction = direction,
            Name = scan.RootName,
            SourcePath = scan.RootPath,
            TargetPath = targetPath,
            TotalBytes = scan.TotalBytes,
            IsFolder = true,
            FileCount = scan.FileCount,
            SourceBackend = sourceBackend,
            TargetBackend = targetBackend,
            FolderScan = scan,
            RemoteExecutor = remoteExecutor,
            CompressFolder = compressFolder && direction == TransferDirection.Upload && remoteExecutor is not null,
            ConflictPolicyOverride = conflictPolicy,
        };
        return AddAndStart(item);
    }

    private TransferItem AddAndStart(TransferItem item)
    {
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
        item.StatusDetail = Localization.TCurrent("i18n.page_vm.transfer.detail_waiting");
        item.CompletedFiles = 0;
        item.ArchiveStage = string.Empty;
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
        item.StatusDetail = Localization.TCurrent("i18n.page_vm.transfer.detail_waiting");
        item.TransferredBytes = 0;
        item.CompletedFiles = 0;
        item.ArchiveStage = string.Empty;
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

    public int RetryFailed()
    {
        var retried = 0;
        foreach (var item in Items.Where(item => item.State == TransferState.Failed).ToList())
            if (Retry(item)) retried++;
        return retried;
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
                item.StatusDetail = Localization.TCurrent("i18n.page_vm.transfer.detail_running");
                item.StartedAt = DateTimeOffset.UtcNow;
                item.FinishedAt = null;
                item.BytesPerSecond = 0;
                item.EtaSeconds = 0;
                OnPropertyChanged(nameof(ActiveCount));
            });
            if (item.IsFolder)
                await RunFolderAsync(item, source, target, token);
            else
                await RunFileAsync(item, source, target, token);
        }
        catch (OperationCanceledException)
        {
            Post(() =>
            {
                item.BytesPerSecond = 0;
                item.EtaSeconds = 0;
                item.ArchiveStage = string.Empty;
                if (item.PauseRequested)
                {
                    item.State = TransferState.Paused;
                    item.StatusDetail = Localization.TCurrent("i18n.page_vm.transfer.detail_paused");
                }
                else
                {
                    item.StatusDetail = Localization.TCurrent("i18n.page_vm.transfer.detail_cancelled");
                    item.FinishedAt = DateTimeOffset.UtcNow;
                    RecordHistory(item, TransferState.Cancelled);
                    item.State = TransferState.Cancelled;
                }
            });
        }
        catch (Exception ex)
        {
            Post(() =>
            {
                item.ErrorMessage = ex.Message;
                item.StatusDetail = Localization.TCurrent("i18n.page_vm.transfer.detail_failed");
                item.FinishedAt = DateTimeOffset.UtcNow;
                item.BytesPerSecond = 0;
                item.EtaSeconds = 0;
                item.ArchiveStage = string.Empty;
                RecordHistory(item, TransferState.Failed);
                item.State = TransferState.Failed;
                ItemFailed?.Invoke(item);
            });
        }
        finally
        {
            lock (_gate) _running--;
            Post(() => OnPropertyChanged(nameof(ActiveCount)));
        }
    }

    private async Task RunFileAsync(TransferItem item, IFileBackend source, IFileBackend target, CancellationToken token)
    {
        var progress = new ProgressMeter(item, Post);
        var finalTarget = await ResolveConflictAsync(item, target, token);
        if (finalTarget is null)
        {
            MarkSkipped(item, Localization.TCurrent("i18n.page_vm.transfer.detail_skipped_file_exists"));
            return;
        }
        Post(() => item.TargetPath = finalTarget);
        var parent = target.Parent(finalTarget);
        if (parent != finalTarget && parent is not ("." or "/"))
            await target.CreateDirectoryAsync(parent, token);
        var partialPath = finalTarget + ".attoy-part";
        var sourceModified = await ReadSourceWriteTimeAsync(source, item.SourcePath, token);
        if (item.Direction == TransferDirection.Upload)
            await UploadWithFallbackAsync(target, item.SourcePath, finalTarget, partialPath, progress.Report, token);
        else
            await DownloadWithFallbackAsync(source, item.SourcePath, finalTarget, partialPath, progress.Report, token);
        var timePreserved = await ApplyWriteTimeAsync(target, finalTarget, sourceModified, token);
        Post(() =>
        {
            if (item.TotalBytes > 0) item.TransferredBytes = item.TotalBytes;
            item.StatusDetail = timePreserved
                ? Localization.TCurrent("i18n.page_vm.transfer.detail_completed")
                : Localization.TCurrent("i18n.page_vm.transfer.detail_completed_time_not_preserved");
            item.FinishedAt = DateTimeOffset.UtcNow;
            item.BytesPerSecond = 0;
            item.EtaSeconds = 0;
            RecordHistory(item, TransferState.Completed);
            item.State = TransferState.Completed;
        });
    }

    private async Task<DateTimeOffset?> ReadSourceWriteTimeAsync(IFileBackend source, string sourcePath, CancellationToken token)
    {
        if (!PreserveTimes) return null;
        try { return await source.GetLastWriteTimeAsync(sourcePath, token); }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { return null; }
    }

    private async Task<bool> ApplyWriteTimeAsync(IFileBackend target, string targetPath, DateTimeOffset? modified, CancellationToken token)
    {
        if (!PreserveTimes || modified is null) return true;
        try
        {
            await target.SetLastWriteTimeAsync(targetPath, modified.Value, token);
            return true;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { return false; }
    }

    private async Task RunFolderAsync(TransferItem item, IFileBackend source, IFileBackend target, CancellationToken token)
    {
        var progress = new ProgressMeter(item, Post);
        var existedBefore = await target.ExistsAsync(item.TargetPath, token);
        var finalTarget = await ResolveConflictAsync(item, target, token);
        if (finalTarget is null)
        {
            MarkSkipped(item, Localization.TCurrent("i18n.page_vm.transfer.detail_skipped_folder_exists"));
            return;
        }
        Post(() => item.TargetPath = finalTarget);
        var files = item.FolderScan?.Files ?? [];
        var directories = item.FolderScan?.Directories ?? [];
        var usedFallback = false;
        if (item.Direction == TransferDirection.Upload && item.CompressFolder
            && item.RemoteExecutor is not null && !existedBefore && files.Count > 0)
        {
            if (await TryCompressedUploadAsync(item, target, finalTarget, progress, token))
                return;
            usedFallback = true;
            Post(() => item.ArchiveStage = Localization.TCurrent("i18n.page_vm.transfer.stage_per_file_fallback"));
        }
        var stage = item.Direction == TransferDirection.Upload
            ? (usedFallback
                ? Localization.TCurrent("i18n.page_vm.transfer.stage_per_file_fallback_upload")
                : Localization.TCurrent("i18n.page_vm.transfer.stage_per_file_upload"))
            : Localization.TCurrent("i18n.page_vm.transfer.stage_per_file_download");
        var timeFailures = await TransferFolderFilesAsync(item, source, target, files, directories, finalTarget, stage, progress, token);
        var detail = usedFallback
            ? Localization.TCurrent("i18n.page_vm.transfer.detail_completed_tar_fallback")
            : Localization.TCurrent("i18n.page_vm.transfer.detail_completed");
        if (timeFailures > 0) detail += Localization.FormatCurrent("i18n.page_vm.transfer.detail_time_failures_format", timeFailures);
        Post(() =>
        {
            if (item.TotalBytes > 0) item.TransferredBytes = item.TotalBytes;
            item.CompletedFiles = item.FileCount;
            item.ArchiveStage = string.Empty;
            item.StatusDetail = detail;
            item.FinishedAt = DateTimeOffset.UtcNow;
            item.BytesPerSecond = 0;
            item.EtaSeconds = 0;
            RecordHistory(item, TransferState.Completed);
            item.State = TransferState.Completed;
        });
    }

    private async Task<bool> TryCompressedUploadAsync(
        TransferItem item,
        IFileBackend target,
        string finalTarget,
        ProgressMeter progress,
        CancellationToken token)
    {
        var executor = item.RemoteExecutor!;
        if (!await RemoteArchiveExtractor.IsAvailableAsync(executor, token)) return false;
        var parent = target.Parent(finalTarget);
        var rootName = target.IsRemote ? RemotePath.FileName(finalTarget) : Path.GetFileName(finalTarget);
        if (string.IsNullOrWhiteSpace(rootName)) rootName = item.Name;
        var localArchive = Path.Combine(Path.GetTempPath(), "attoy-upload-" + Guid.NewGuid().ToString("N") + ".tar.gz");
        var remoteArchive = target.Combine(parent, ".attoy-upload-" + Guid.NewGuid().ToString("N") + ".tar.gz");
        var remoteArchiveCreated = false;
        try
        {
            Post(() =>
            {
                item.ArchiveStage = Localization.TCurrent("i18n.page_vm.transfer.stage_compressing");
                item.StatusDetail = Localization.TCurrent("i18n.page_vm.transfer.detail_compressing");
            });
            var scan = item.FolderScan!;
            var archiveLength = await FolderArchiveBuilder.CreateTarGzAsync(scan, rootName, localArchive, token);
            token.ThrowIfCancellationRequested();
            Post(() =>
            {
                item.ArchiveStage = Localization.TCurrent("i18n.page_vm.transfer.stage_uploading_archive");
                item.StatusDetail = Localization.TCurrent("i18n.page_vm.transfer.detail_uploading_archive");
            });
            var partial = remoteArchive + ".attoy-part";
            void OnArchiveProgress(long position)
            {
                var ratio = archiveLength > 0 ? Math.Clamp((double)Math.Max(0, position) / archiveLength, 0, 1) : 1;
                progress.Report((long)Math.Round(item.TotalBytes * ratio));
            }
            remoteArchiveCreated = true;
            await UploadWithFallbackAsync(target, localArchive, remoteArchive, partial, OnArchiveProgress, token);
            Post(() =>
            {
                item.ArchiveStage = Localization.TCurrent("i18n.page_vm.transfer.stage_extracting");
                item.StatusDetail = Localization.TCurrent("i18n.page_vm.transfer.detail_extracting");
            });
            RemoteCommandResult result;
            try
            {
                result = await RemoteArchiveExtractor.ExtractAsync(executor, remoteArchive, parent, token);
            }
            catch (OperationCanceledException)
            {
                await RemoveRemoteArchiveBestEffortAsync(executor, remoteArchive);
                throw;
            }
            catch
            {
                await RemoveRemoteArchiveBestEffortAsync(executor, remoteArchive);
                throw;
            }
            if (!result.Success)
            {
                await RemoveRemoteArchiveBestEffortAsync(executor, remoteArchive);
                var error = string.IsNullOrWhiteSpace(result.CombinedOutput)
                    ? Localization.FormatCurrent("i18n.page_vm.transfer.error_exit_code_format", result.ExitCode)
                    : result.CombinedOutput;
                throw new IOException(Localization.FormatCurrent("i18n.page_vm.transfer.error_extract_failed_format", error));
            }
            Post(() =>
            {
                if (item.TotalBytes > 0) item.TransferredBytes = item.TotalBytes;
                item.CompletedFiles = item.FileCount;
                item.ArchiveStage = string.Empty;
                item.StatusDetail = Localization.TCurrent("i18n.page_vm.transfer.detail_completed_compressed");
                item.FinishedAt = DateTimeOffset.UtcNow;
                item.BytesPerSecond = 0;
                item.EtaSeconds = 0;
                RecordHistory(item, TransferState.Completed);
                item.State = TransferState.Completed;
            });
            return true;
        }
        catch
        {
            if (remoteArchiveCreated) await RemoveRemoteArchiveBestEffortAsync(executor, remoteArchive);
            throw;
        }
        finally
        {
            try { if (File.Exists(localArchive)) File.Delete(localArchive); } catch (IOException) { }
        }
    }

    private async Task<int> TransferFolderFilesAsync(
        TransferItem item,
        IFileBackend source,
        IFileBackend target,
        IReadOnlyList<FolderTransferFile> files,
        IReadOnlyList<string> directories,
        string finalTarget,
        string stagePrefix,
        ProgressMeter progress,
        CancellationToken token)
    {
        await target.CreateDirectoryAsync(finalTarget, token);
        foreach (var directory in directories)
            await target.CreateDirectoryAsync(target.Combine(finalTarget, directory), token);
        var baseOffset = 0L;
        var completed = 0;
        var timeFailures = 0;
        foreach (var file in files)
        {
            token.ThrowIfCancellationRequested();
            var destination = target.Combine(finalTarget, file.RelativePath);
            var partial = destination + ".attoy-part";
            var sourceModified = await ReadSourceWriteTimeAsync(source, file.FullPath, token);
            var offset = baseOffset;
            void OnProgress(long position)
            {
                var clamped = Math.Clamp(position, 0, file.Size);
                progress.Report(offset + clamped);
            }
            if (item.Direction == TransferDirection.Upload)
                await UploadWithFallbackAsync(target, file.FullPath, destination, partial, OnProgress, token);
            else
                await DownloadWithFallbackAsync(source, file.FullPath, destination, partial, OnProgress, token);
            if (!await ApplyWriteTimeAsync(target, destination, sourceModified, token)) timeFailures++;
            baseOffset += file.Size;
            completed++;
            var done = completed;
            var doneBytes = baseOffset;
            Post(() =>
            {
                item.CompletedFiles = done;
                item.TransferredBytes = Math.Min(doneBytes, item.TotalBytes);
                item.StatusDetail = Localization.FormatCurrent("i18n.page_vm.transfer.stage_progress_format", stagePrefix, done, files.Count);
            });
        }
        return timeFailures;
    }

    private async Task RemoveRemoteArchiveBestEffortAsync(IRemoteCommandExecutor executor, string archivePath)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        await RemoteArchiveExtractor.RemoveAsync(executor, archivePath, cts.Token);
        await RemoteArchiveExtractor.RemoveAsync(executor, archivePath + ".attoy-part", cts.Token);
    }

    private static async Task UploadWithFallbackAsync(
        IFileBackend target,
        string localPath,
        string remotePath,
        string partialPath,
        Action<long> progress,
        CancellationToken token)
    {
        try
        {
            await target.UploadResumableAsync(localPath, remotePath, partialPath, progress, token);
        }
        catch (NotSupportedException)
        {
            await target.UploadAsync(localPath, remotePath, progress, token);
        }
    }

    private static async Task DownloadWithFallbackAsync(
        IFileBackend source,
        string remotePath,
        string localPath,
        string partialPath,
        Action<long> progress,
        CancellationToken token)
    {
        try
        {
            await source.DownloadResumableAsync(remotePath, localPath, partialPath, progress, token);
        }
        catch (NotSupportedException)
        {
            await source.DownloadAsync(remotePath, localPath, progress, token);
        }
    }

    private async Task<string?> ResolveConflictAsync(TransferItem item, IFileBackend target, CancellationToken token)
    {
        var targetPath = item.TargetPath;
        if (!await target.ExistsAsync(targetPath, token)) return targetPath;
        var policy = item.ConflictPolicyOverride ?? ConflictPolicy;
        if (policy == TransferConflictPolicy.Skip) return null;
        if (policy == TransferConflictPolicy.Replace) return targetPath;
        var parent = target.Parent(targetPath);
        var name = targetPath.Replace('\\', '/');
        var slash = name.LastIndexOf('/');
        if (slash >= 0) name = name[(slash + 1)..];
        if (item.IsFolder)
        {
            for (var i = 1; i < 10_000; i++)
            {
                var candidate = target.Combine(parent, $"{name} ({i})");
                if (!await target.ExistsAsync(candidate, token)) return candidate;
            }
            throw new IOException(Localization.TCurrent("i18n.page_vm.transfer.error_no_unique_folder_name"));
        }
        var dot = name.LastIndexOf('.');
        var stem = dot > 0 ? name[..dot] : name;
        var extension = dot > 0 ? name[dot..] : string.Empty;
        for (var i = 1; i < 10_000; i++)
        {
            var candidate = target.Combine(parent, $"{stem} ({i}){extension}");
            if (!await target.ExistsAsync(candidate, token)) return candidate;
        }
        throw new IOException(Localization.TCurrent("i18n.page_vm.transfer.error_no_unique_file_name"));
    }

    private void MarkSkipped(TransferItem item, string detail)
    {
        Post(() =>
        {
            item.StatusDetail = detail;
            item.FinishedAt = DateTimeOffset.UtcNow;
            item.BytesPerSecond = 0;
            item.EtaSeconds = 0;
            item.ArchiveStage = string.Empty;
            RecordHistory(item, TransferState.Skipped);
            item.State = TransferState.Skipped;
        });
    }

    private void RecordHistory(TransferItem item, TransferState state) => HistoryStore.Record(item, state);

    private void Post(Action action)
    {
        if (_ui is null || SynchronizationContext.Current == _ui) action();
        else _ui.Post(_ => action(), null);
    }

    private sealed class ProgressMeter
    {
        private readonly TransferItem _item;
        private readonly Action<Action> _post;
        private readonly Stopwatch _watch = Stopwatch.StartNew();
        private double _lastSampleSeconds;
        private long _lastSampleBytes;
        private double _speed;

        public ProgressMeter(TransferItem item, Action<Action> post)
        {
            _item = item;
            _post = post;
        }

        public void Report(long value)
        {
            var total = _item.TotalBytes;
            var clamped = total > 0 ? Math.Clamp(value, 0, total) : Math.Max(0, value);
            var elapsed = _watch.Elapsed.TotalSeconds;
            var eta = 0.0;
            var sampled = false;
            if (elapsed - _lastSampleSeconds >= 0.2)
            {
                var deltaBytes = Math.Max(0, clamped - _lastSampleBytes);
                if (elapsed > _lastSampleSeconds) _speed = deltaBytes / (elapsed - _lastSampleSeconds);
                _lastSampleSeconds = elapsed;
                _lastSampleBytes = clamped;
                eta = _speed > 0 && total > clamped ? (total - clamped) / _speed : 0;
                sampled = true;
            }
            _post(() =>
            {
                _item.TransferredBytes = clamped;
                if (sampled)
                {
                    _item.BytesPerSecond = _speed;
                    _item.EtaSeconds = eta;
                }
            });
        }
    }
}
