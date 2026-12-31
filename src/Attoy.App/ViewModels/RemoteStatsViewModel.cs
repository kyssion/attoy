using System.Collections.ObjectModel;
using System.Globalization;
using Attoy.Remote;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Attoy.App.Services;

namespace Attoy.App.ViewModels;

public sealed record RemoteStatsHistoryItem(DateTimeOffset Timestamp, RemoteStatsSample Sample)
{
    public string TimeLabel => Timestamp.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
    public string CpuText => Sample.CpuPercent.ToString("0.0", CultureInfo.InvariantCulture) + "%";
    public string MemoryText => $"{RemoteStatsFormat.Bytes(Sample.MemoryUsedBytes)} / {RemoteStatsFormat.Bytes(Sample.MemoryTotalBytes)}";
    public string NetworkText => $"↓ {RemoteStatsFormat.Rate(Sample.ReceiveBytesPerSecond)} · ↑ {RemoteStatsFormat.Rate(Sample.SendBytesPerSecond)}";
    public string Summary => Localization.FormatCurrent("i18n.terminal_vm.stats_summary_format", CpuText, MemoryText, NetworkText);
}

/// <summary>
/// View state for one monitored SSH session. Rendering is fed by <see cref="RemoteStatsSession"/>
/// and bounded to the latest 120 history rows; starting/stopping never blocks the UI thread.
/// </summary>
public sealed partial class RemoteStatsViewModel : ObservableObject, IDisposable
{
    public const int MaxHistory = 120;

    private readonly Action<Action> _dispatch;
    private RemoteStatsSession? _session;
    private CancellationTokenSource? _cts;
    private Task? _runTask;
    private Func<IRemoteCommandRunner?>? _runnerFactory;
    private string? _targetKey;
    private bool _disposed;

    public RemoteStatsViewModel(Action<Action>? dispatch = null)
    {
        if (dispatch is not null)
        {
            _dispatch = dispatch;
        }
        else
        {
            var context = SynchronizationContext.Current;
            _dispatch = context is null
                ? static action => action()
                : action => context.Post(_ => action(), null);
        }
    }

    public ObservableCollection<RemoteStatsHistoryItem> History { get; } = [];
    public IReadOnlyList<int> IntervalOptions => RemoteStatsCommand.AllowedIntervals;

    [ObservableProperty] private int _intervalSeconds = 2;
    [ObservableProperty] private string _targetLabel = Localization.TCurrent("i18n.terminal_vm.stats_target_none");
    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private string _statusMessage = Localization.TCurrent("i18n.terminal_vm.stats_status_idle");
    [ObservableProperty] private string _errorMessage = string.Empty;
    [ObservableProperty] private string _cpuText = "—";
    [ObservableProperty] private string _memoryText = "—";
    [ObservableProperty] private string _swapText = "—";
    [ObservableProperty] private string _networkText = "—";
    [ObservableProperty] private string _loadText = "—";
    [ObservableProperty] private string _disksText = "—";
    [ObservableProperty] private string _gpusText = "—";
    [ObservableProperty] private string _coresText = "—";
    [ObservableProperty] private string _uptimeText = "—";
    [ObservableProperty] private string _lastUpdateText = "—";

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);
    public bool HasHistory => History.Count > 0;
    public bool CanStart => !IsRunning;
    public bool CanStop => IsRunning;

    partial void OnErrorMessageChanged(string value) => OnPropertyChanged(nameof(HasError));
    partial void OnIsRunningChanged(bool value)
    {
        OnPropertyChanged(nameof(CanStart));
        OnPropertyChanged(nameof(CanStop));
        StartMonitoringCommand.NotifyCanExecuteChanged();
        StopMonitoringCommand.NotifyCanExecuteChanged();
    }

    public void Configure(Func<IRemoteCommandRunner?>? runnerFactory, string targetLabel, string? targetKey = null)
    {
        var keyChanged = !string.Equals(_targetKey, targetKey, StringComparison.Ordinal);
        if (IsRunning && keyChanged) StopCore(Localization.TCurrent("i18n.terminal_vm.stats_status_target_switched"));
        _runnerFactory = runnerFactory;
        _targetKey = targetKey;
        TargetLabel = targetLabel;
    }

    public void ClearHistory()
    {
        History.Clear();
        OnPropertyChanged(nameof(HasHistory));
    }

    [RelayCommand(CanExecute = nameof(CanStart))]
    private void StartMonitoring()
    {
        if (_disposed || IsRunning) return;
        ErrorMessage = string.Empty;
        var runner = _runnerFactory?.Invoke();
        if (runner is null)
        {
            ErrorMessage = Localization.TCurrent("i18n.terminal_vm.stats_error_no_session");
            StatusMessage = Localization.TCurrent("i18n.terminal_vm.stats_status_cannot_start");
            return;
        }
        var session = new RemoteStatsSession(runner, IntervalSeconds);
        session.SampleReceived += sample => OnSampleReceived(session, sample);
        _session = session;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        StatusMessage = Localization.FormatCurrent("i18n.terminal_vm.stats_status_starting_format", TargetLabel, IntervalSeconds);
        IsRunning = true;
        _runTask = Task.Run(async () =>
        {
            try
            {
                await session.RunAsync(token).ConfigureAwait(false);
                _dispatch(() => CompleteRun(session, null, canceled: false));
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                _dispatch(() => CompleteRun(session, null, canceled: true));
            }
            catch (Exception ex)
            {
                _dispatch(() => CompleteRun(session, ex, canceled: false));
            }
        });
    }

    [RelayCommand(CanExecute = nameof(CanStop))]
    private void StopMonitoring() => StopCore(Localization.TCurrent("i18n.terminal_vm.stats_status_stopped"));

    private void StopCore(string status)
    {
        var cts = _cts;
        _cts = null;
        _session = null;
        _runTask = null;
        try { cts?.Cancel(); } catch (Exception) { }
        try { cts?.Dispose(); } catch (Exception) { }
        StatusMessage = status;
        if (IsRunning) IsRunning = false;
    }

    private void OnSampleReceived(RemoteStatsSession session, RemoteStatsSample sample) =>
        _dispatch(() => ApplySample(session, sample));

    private void ApplySample(RemoteStatsSession session, RemoteStatsSample sample)
    {
        if (_disposed || !ReferenceEquals(_session, session)) return;
        var item = new RemoteStatsHistoryItem(DateTimeOffset.Now, sample);
        // Update every derived field before publishing the history row so observers
        // that wait for History.Count == 1 never see a half-applied sample.
        CpuText = item.CpuText;
        MemoryText = $"{item.MemoryText} ({sample.MemoryPercent.ToString("0.0", CultureInfo.InvariantCulture)}%)";
        SwapText = sample.SwapTotalBytes is { } swapTotal
            ? $"{RemoteStatsFormat.Bytes(sample.SwapUsedBytes ?? 0)} / {RemoteStatsFormat.Bytes(swapTotal)}"
            : Localization.TCurrent("i18n.terminal_vm.stats_value_not_provided");
        NetworkText = item.NetworkText + (string.IsNullOrEmpty(sample.NetworkInterface) ? string.Empty : $" · {sample.NetworkInterface}");
        LoadText = sample.LoadAverage is { } load
            ? $"{load.OneMinute.ToString("0.00", CultureInfo.InvariantCulture)} / {load.FiveMinutes.ToString("0.00", CultureInfo.InvariantCulture)} / {load.FifteenMinutes.ToString("0.00", CultureInfo.InvariantCulture)}"
            : "—";
        DisksText = sample.Disks.Count == 0
            ? "—"
            : string.Join(" · ", sample.Disks.Take(3).Select(d =>
                $"{d.MountPoint} {d.UsedPercent.ToString("0", CultureInfo.InvariantCulture)}% ({RemoteStatsFormat.Bytes(d.UsedBytes)}/{RemoteStatsFormat.Bytes(d.TotalBytes)})")) +
              (sample.Disks.Count > 3 ? Localization.FormatCurrent("i18n.terminal_vm.stats_disks_more_format", sample.Disks.Count) : string.Empty);
        GpusText = sample.Gpus.Count == 0
            ? Localization.TCurrent("i18n.terminal_vm.stats_gpu_unavailable")
            : string.Join(" · ", sample.Gpus.Select(g =>
                g.Name +
                (g.UtilizationPercent is { } util ? $" {util.ToString("0", CultureInfo.InvariantCulture)}%" : string.Empty) +
                (g.TemperatureCelsius is { } temp ? $" {temp.ToString("0", CultureInfo.InvariantCulture)}°C" : string.Empty)));
        CoresText = sample.Cores.Count == 0
            ? "—"
            : string.Join(" ", sample.Cores.Take(16).Select(c =>
                $"{c.Id}:{c.Percent.ToString("0", CultureInfo.InvariantCulture)}%")) +
              (sample.Cores.Count > 16 ? Localization.FormatCurrent("i18n.terminal_vm.stats_cores_total_format", sample.Cores.Count) : string.Empty);
        UptimeText = RemoteStatsFormat.Uptime(sample.UptimeSeconds);
        LastUpdateText = item.TimeLabel;
        StatusMessage = Localization.FormatCurrent("i18n.terminal_vm.stats_status_running_format", item.TimeLabel);
        History.Add(item);
        while (History.Count > MaxHistory) History.RemoveAt(0);
        OnPropertyChanged(nameof(HasHistory));
    }

    private void CompleteRun(RemoteStatsSession session, Exception? error, bool canceled)
    {
        if (!ReferenceEquals(_session, session)) return;
        _session = null;
        _runTask = null;
        try { _cts?.Dispose(); } catch (Exception) { }
        _cts = null;
        if (error is not null)
        {
            // Publish status before the error flag so observers waiting on HasError
            // always see the terminal status as well.
            StatusMessage = Localization.TCurrent("i18n.terminal_vm.stats_status_failed");
            ErrorMessage = error.Message;
        }
        else
        {
            StatusMessage = canceled
                ? Localization.TCurrent("i18n.terminal_vm.stats_status_stopped")
                : Localization.TCurrent("i18n.terminal_vm.stats_status_ended");
        }
        IsRunning = false;
    }

    public Task? RunTask => _runTask;

    /// <summary>Stops an active run without changing the configured target.</summary>
    public void Stop(string? status = null) =>
        StopCore(status ?? Localization.TCurrent("i18n.terminal_vm.stats_status_stopped"));

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopCore(Localization.TCurrent("i18n.terminal_vm.stats_status_disposed"));
    }
}

public sealed record MonitorTargetItem(TerminalSessionViewModel Session)
{
    public string SessionKey => Session.SessionKey;
    public string DisplayName => Session is SshTerminalViewModel ssh && ssh.IsConnected
        ? $"{ssh.HostLabel} · {ssh.Subtitle}"
        : Session.Title;
    public string Detail => Localization.TCurrent("i18n.terminal_vm.monitor_target_detail");
}

/// <summary>Real monitor page: choose an active SSH session and run explicit remote sampling.</summary>
public sealed partial class MonitorPageViewModel : PageViewModel, IDisposable
{
    private readonly Func<IEnumerable<TerminalSessionViewModel>> _sessions;
    private readonly Func<TerminalSessionViewModel, IRemoteCommandRunner?> _runnerFactory;
    private readonly AppBackgroundTasks? _tasks;

    public MonitorPageViewModel(
        Func<IEnumerable<TerminalSessionViewModel>> sessions,
        Func<TerminalSessionViewModel, IRemoteCommandRunner?>? runnerFactory = null,
        AppBackgroundTasks? tasks = null)
    {
        _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
        _runnerFactory = runnerFactory ?? (session => session is SshTerminalViewModel { IsConnected: true } ssh
            ? new Attoy.App.Services.SshRemoteCommandRunner(ssh.Session)
            : null);
        _tasks = tasks;
        Monitor = new RemoteStatsViewModel();
        ReloadTargets();
        if (_tasks is not null) _tasks.Changed += OnBackgroundTasksChanged;
        RefreshTasks();
    }

    public ObservableCollection<AppBackgroundTaskSnapshot> ActiveTasks { get; } = [];
    public ObservableCollection<AppBackgroundTaskSnapshot> QueuedTasks { get; } = [];
    public ObservableCollection<AppBackgroundTaskRecord> RecentTasks { get; } = [];
    public bool HasRecentTasks => RecentTasks.Count > 0;
    public bool HasActiveTasks => ActiveTasks.Count > 0;
    public bool HasQueuedTasks => QueuedTasks.Count > 0;
    public int ActiveTaskCount => _tasks?.ActiveCount ?? 0;
    public string BackgroundTaskSummary => _tasks is null
        ? Localization.TCurrent("monitor.tasks_not_connected")
        : Localization.FormatCurrent("monitor.tasks_summary_format",
            _tasks.ActiveCount, _tasks.CompletedCount, _tasks.FailedCount);
    public string BackgroundTaskError => _tasks?.LastError ?? string.Empty;
    public bool HasBackgroundTaskError => !string.IsNullOrWhiteSpace(BackgroundTaskError);

    private void OnBackgroundTasksChanged()
    {
        if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) RefreshTasks();
        else Avalonia.Threading.Dispatcher.UIThread.Post(RefreshTasks);
    }

    public void RefreshTasks()
    {
        ActiveTasks.Clear();
        QueuedTasks.Clear();
        RecentTasks.Clear();
        if (_tasks is not null)
        {
            foreach (var task in _tasks.ActiveTasks) ActiveTasks.Add(task);
            foreach (var task in _tasks.QueuedTasks) QueuedTasks.Add(task);
            foreach (var record in _tasks.History.Reverse().Take(8)) RecentTasks.Add(record);
        }
        OnPropertyChanged(nameof(HasRecentTasks));
        OnPropertyChanged(nameof(HasActiveTasks));
        OnPropertyChanged(nameof(HasQueuedTasks));
        OnPropertyChanged(nameof(ActiveTaskCount));
        OnPropertyChanged(nameof(BackgroundTaskSummary));
        OnPropertyChanged(nameof(BackgroundTaskError));
        OnPropertyChanged(nameof(HasBackgroundTaskError));
    }

    [RelayCommand]
    private void CancelAllBackgroundTasks()
    {
        _tasks?.CancelAll();
        RefreshTasks();
    }

    [RelayCommand]
    private void CancelBackgroundTask(Guid id)
    {
        _tasks?.Cancel(id);
        RefreshTasks();
    }

    public override string Title => Localization.TCurrent("i18n.terminal_vm.monitor_title");
    public override string Subtitle => Localization.TCurrent("i18n.terminal_vm.monitor_subtitle");
    public RemoteStatsViewModel Monitor { get; }
    public ObservableCollection<MonitorTargetItem> Targets { get; } = [];
    [ObservableProperty] private MonitorTargetItem? _selectedTarget;
    public bool HasTargets => Targets.Count > 0;
    public bool HasSelectedTarget => SelectedTarget is not null;
    public string EmptyHint => Localization.TCurrent("i18n.terminal_vm.monitor_empty_hint");

    public void ReloadTargets()
    {
        var previousKey = SelectedTarget?.SessionKey;
        var selected = -1;
        var previousMonitorRunning = Monitor.IsRunning;
        // Keep selection stable when the same session is still present.
        Targets.Clear();
        var sessions = _sessions()
            .Where(session => session is SshTerminalViewModel { IsConnected: true })
            .GroupBy(session => session.SessionKey)
            .Select(group => group.First())
            .ToList();
        foreach (var session in sessions) Targets.Add(new MonitorTargetItem(session));
        OnPropertyChanged(nameof(HasTargets));
        selected = Targets.ToList().FindIndex(t => t.SessionKey == previousKey);
        if (selected < 0 && Targets.Count > 0) selected = 0;
        if (selected < 0)
        {
            SelectedTarget = null;
            Monitor.Configure(null, Localization.TCurrent("i18n.terminal_vm.stats_target_none"), null);
        }
        else if (previousMonitorRunning && Targets[selected].SessionKey != previousKey)
        {
            SelectedTarget = Targets[selected];
        }
        else
        {
            // Re-assign to refresh detail/connection state while preserving an active run on the same session.
            var target = Targets[selected];
            if (ReferenceEquals(SelectedTarget, target))
            {
                Monitor.Configure(() => _runnerFactory(target.Session), target.DisplayName, target.SessionKey);
            }
            else
            {
                SelectedTarget = target;
            }
        }
    }

    partial void OnSelectedTargetChanged(MonitorTargetItem? value)
    {
        OnPropertyChanged(nameof(HasSelectedTarget));
        if (value is null)
        {
            Monitor.Configure(null, Localization.TCurrent("i18n.terminal_vm.stats_target_none"), null);
            return;
        }
        Monitor.Configure(() => _runnerFactory(value.Session), value.DisplayName, value.SessionKey);
    }

    [RelayCommand]
    private void RefreshTargets() => ReloadTargets();

    public void Dispose()
    {
        if (_tasks is not null) _tasks.Changed -= OnBackgroundTasksChanged;
        Monitor.Dispose();
    }
}
