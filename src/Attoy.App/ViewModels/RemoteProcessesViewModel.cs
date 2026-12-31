using System.Collections.ObjectModel;
using System.Globalization;
using Attoy.App.Services;
using Attoy.Remote;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Attoy.App.ViewModels;

public sealed record RemoteProcessSortOption(string Value, string Label);

public sealed record RemoteProcessItem(RemoteProcessInfo Process)
{
    public string Key => Process.Key;
    public string PidText => Process.Pid.ToString(CultureInfo.InvariantCulture);
    public string ParentPidText => Process.ParentPid.ToString(CultureInfo.InvariantCulture);
    public string User => Process.User;
    public string State => Process.State;
    public string CpuText => Process.CpuPercent.ToString("0.0", CultureInfo.InvariantCulture) + "%";
    public string MemoryText => Process.MemoryPercent.ToString("0.0", CultureInfo.InvariantCulture) + "%";
    public string ResidentText => RemoteStatsFormat.Bytes(Process.ResidentBytes);
    public string VirtualText => RemoteStatsFormat.Bytes(Process.VirtualBytes);
    public string Elapsed => Process.Elapsed;
    public string Command => Process.Command;
    public string SummaryLine =>
        Localization.FormatCurrent("i18n.terminal_vm.process_summary_line",
            PidText, ParentPidText, User, State, CpuText, MemoryText, ResidentText, VirtualText, Elapsed);
}

/// <summary>
/// Remote process tool window state. Queries and actions run one at a time over
/// the owning SSH session; closing the window cancels in-flight work without
/// touching the connection. Confirmation stays inside the tool window.
/// </summary>
public sealed partial class RemoteProcessesViewModel : ObservableObject, IDisposable
{
    private enum PendingKind { Signal, Renice }

    private sealed record PendingAction(
        PendingKind Kind,
        RemoteProcessInfo Process,
        RemoteProcessSignal Signal,
        int Nice,
        string Description);

    private readonly RemoteProcessClient _client;
    private readonly Action<Action> _dispatch;
    private readonly List<RemoteProcessInfo> _all = [];
    private CancellationTokenSource? _refreshCts;
    private int _refreshGeneration;
    private PendingAction? _pending;
    private bool _disposed;

    public RemoteProcessesViewModel(IRemoteCommandExecutor executor, string sessionTitle, Action<Action>? dispatch = null)
    {
        _client = new RemoteProcessClient(executor ?? throw new ArgumentNullException(nameof(executor)));
        _dispatch = dispatch ?? DefaultDispatch();
        SessionTitle = sessionTitle ?? string.Empty;
        SelectedSort = SortOptions[0];
    }

    private static Action<Action> DefaultDispatch()
    {
        var context = SynchronizationContext.Current;
        return context is null
            ? static action => action()
            : action => context.Post(_ => action(), null);
    }

    public string SessionTitle { get; }
    public IReadOnlyList<RemoteProcessSortOption> SortOptions { get; } =
    [
        new("cpu", Localization.TCurrent("i18n.terminal_vm.process_sort_cpu_desc")),
        new("memory", Localization.TCurrent("i18n.terminal_vm.process_sort_memory_desc")),
        new("pid", Localization.TCurrent("i18n.terminal_vm.process_sort_pid_asc")),
        new("command", Localization.TCurrent("i18n.terminal_vm.process_sort_command_name")),
    ];
    public ObservableCollection<RemoteProcessItem> Processes { get; } = [];

    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private RemoteProcessSortOption _selectedSort;
    [ObservableProperty] private RemoteProcessItem? _selectedProcess;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string _statusMessage = Localization.TCurrent("i18n.terminal_vm.process_status_initial");
    [ObservableProperty] private string _errorMessage = string.Empty;
    [ObservableProperty] private string _niceInput = "10";
    [ObservableProperty] private bool _isConfirming;
    [ObservableProperty] private string _confirmMessage = string.Empty;
    [ObservableProperty] private string _lastRefreshedText = "—";

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);
    public bool HasProcesses => Processes.Count > 0;
    public bool HasSelection => SelectedProcess is not null;
    public bool CanAct => SelectedProcess is not null && !IsLoading && !IsConfirming;
    public bool CanRefresh => !IsLoading && !IsConfirming;
    public string CountText => Localization.FormatCurrent("i18n.terminal_vm.process_count_format", Processes.Count, _all.Count);
    public string SelectedCommand => SelectedProcess?.Command ?? Localization.TCurrent("i18n.terminal_vm.process_selected_command_empty");

    partial void OnErrorMessageChanged(string value) => OnPropertyChanged(nameof(HasError));
    partial void OnIsLoadingChanged(bool value)
    {
        OnPropertyChanged(nameof(CanAct));
        OnPropertyChanged(nameof(CanRefresh));
    }
    partial void OnIsConfirmingChanged(bool value)
    {
        OnPropertyChanged(nameof(CanAct));
        OnPropertyChanged(nameof(CanRefresh));
    }
    partial void OnSearchQueryChanged(string value) => RebuildView();
    partial void OnSelectedSortChanged(RemoteProcessSortOption value) => RebuildView(false);
    partial void OnSelectedProcessChanged(RemoteProcessItem? value)
    {
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(CanAct));
        OnPropertyChanged(nameof(SelectedCommand));
    }

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync(null);

    private async Task LoadAsync(string? completionStatus)
    {
        if (_disposed) return;
        CancelRefresh();
        var cts = new CancellationTokenSource();
        _refreshCts = cts;
        var generation = ++_refreshGeneration;
        ErrorMessage = string.Empty;
        IsLoading = true;
        StatusMessage = Localization.TCurrent("i18n.terminal_vm.process_status_loading");

        try
        {
            var list = await _client.ListProcessesAsync(cts.Token).ConfigureAwait(false);
            if (_disposed || generation != _refreshGeneration || cts.IsCancellationRequested) return;
            _dispatch(() =>
            {
                if (_disposed || generation != _refreshGeneration) return;
                _all.Clear();
                _all.AddRange(list);
                LastRefreshedText = DateTimeOffset.Now.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
                RebuildView();
                IsLoading = false;
                StatusMessage = completionStatus ?? (list.Count == 0
                    ? Localization.TCurrent("i18n.terminal_vm.process_status_empty")
                    : Localization.FormatCurrent("i18n.terminal_vm.process_status_loaded_format", list.Count));
            });
        }
        catch (OperationCanceledException)
        {
            if (!_disposed && generation == _refreshGeneration)
                _dispatch(() =>
                {
                    if (generation != _refreshGeneration) return;
                    IsLoading = false;
                    StatusMessage = Localization.TCurrent("i18n.terminal_vm.process_status_load_canceled");
                });
        }
        catch (Exception ex) when (ex is RemoteProcessException or IOException or ObjectDisposedException)
        {
            if (_disposed || generation != _refreshGeneration) return;
            _dispatch(() =>
            {
                if (_disposed || generation != _refreshGeneration) return;
                ErrorMessage = ex.Message;
                StatusMessage = Localization.TCurrent("i18n.terminal_vm.process_status_load_failed");
                IsLoading = false;
            });
        }
        finally
        {
            if (ReferenceEquals(_refreshCts, cts))
            {
                _refreshCts = null;
                cts.Dispose();
            }
        }
    }

    private void CancelRefresh()
    {
        var cts = _refreshCts;
        _refreshCts = null;
        if (cts is not null)
        {
            try { cts.Cancel(); } catch (Exception) { }
            try { cts.Dispose(); } catch (Exception) { }
        }
    }

    private void RebuildView(bool preserveSelection = true)
    {
        var selectedKey = preserveSelection ? SelectedProcess?.Key : null;
        var query = SearchQuery.Trim();
        IEnumerable<RemoteProcessInfo> filtered = _all;
        if (query.Length > 0)
        {
            filtered = filtered.Where(p =>
                p.Pid.ToString(CultureInfo.InvariantCulture).Contains(query, StringComparison.Ordinal) ||
                p.User.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                p.State.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                p.Command.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                p.Elapsed.Contains(query, StringComparison.OrdinalIgnoreCase));
        }
        var sort = SelectedSort?.Value ?? "cpu";
        filtered = sort switch
        {
            "memory" => filtered.OrderByDescending(p => p.MemoryPercent).ThenBy(p => p.Pid),
            "pid" => filtered.OrderBy(p => p.Pid),
            "command" => filtered.OrderBy(p => p.Command, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Pid),
            _ => filtered.OrderByDescending(p => p.CpuPercent).ThenBy(p => p.Pid),
        };
        var next = filtered.Take(RemoteProcessCommands.MaxProcesses).Select(p => new RemoteProcessItem(p)).ToList();
        Processes.Clear();
        foreach (var item in next) Processes.Add(item);
        SelectedProcess = next.FirstOrDefault(item => item.Key == selectedKey) ?? next.FirstOrDefault();
        OnPropertyChanged(nameof(HasProcesses));
        OnPropertyChanged(nameof(CountText));
    }

    [RelayCommand]
    private void RequestTerminate() => RequestSignal(RemoteProcessSignal.Terminate, "SIGTERM");

    [RelayCommand]
    private void RequestKill() => RequestSignal(RemoteProcessSignal.Kill, "SIGKILL");

    private void RequestSignal(RemoteProcessSignal signal, string label)
    {
        if (!CanAct || SelectedProcess is not { } item) return;
        var process = item.Process;
        if (!RemoteProcessCommands.IsActionPid(process.Pid))
        {
            ErrorMessage = Localization.TCurrent("i18n.terminal_vm.process_error_signal_blocked");
            return;
        }
        ErrorMessage = string.Empty;
        var description = Localization.FormatCurrent("i18n.terminal_vm.process_action_signal_description", process.Pid, label);
        _pending = new PendingAction(PendingKind.Signal, process, signal, 0, description);
        ConfirmMessage = Localization.FormatCurrent("i18n.terminal_vm.process_confirm_format",
            description, process.User, Shorten(process.Command, 120));
        IsConfirming = true;
        StatusMessage = Localization.TCurrent("i18n.terminal_vm.process_status_await_confirm");
    }

    [RelayCommand]
    private void RequestRenice()
    {
        if (!CanAct || SelectedProcess is not { } item) return;
        var process = item.Process;
        if (!RemoteProcessCommands.IsActionPid(process.Pid))
        {
            ErrorMessage = Localization.TCurrent("i18n.terminal_vm.process_error_renice_blocked");
            return;
        }
        if (!int.TryParse(NiceInput.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var nice) ||
            !RemoteProcessCommands.IsValidNice(nice))
        {
            ErrorMessage = Localization.TCurrent("i18n.terminal_vm.process_error_nice_invalid");
            return;
        }
        ErrorMessage = string.Empty;
        var description = Localization.FormatCurrent("i18n.terminal_vm.process_action_renice_description", process.Pid, nice);
        _pending = new PendingAction(PendingKind.Renice, process, RemoteProcessSignal.Terminate, nice, description);
        ConfirmMessage = Localization.FormatCurrent("i18n.terminal_vm.process_confirm_format",
            description, process.User, Shorten(process.Command, 120));
        IsConfirming = true;
        StatusMessage = Localization.TCurrent("i18n.terminal_vm.process_status_await_confirm");
    }

    [RelayCommand]
    private async Task ConfirmActionAsync()
    {
        if (_pending is not { } pending || IsLoading || _disposed) return;
        _pending = null;
        IsConfirming = false;
        ErrorMessage = string.Empty;
        IsLoading = true;
        StatusMessage = Localization.FormatCurrent("i18n.terminal_vm.process_status_executing_format", pending.Description);
        try
        {
            string result;
            if (pending.Kind == PendingKind.Signal)
                result = await _client.SignalAsync(pending.Process.Pid, pending.Signal);
            else
                result = await _client.ReniceAsync(pending.Process.Pid, pending.Nice);
            if (_disposed) return;
            var message = result == "成功"
                ? Localization.FormatCurrent("i18n.terminal_vm.process_status_executed_format", pending.Description)
                : Localization.FormatCurrent("i18n.terminal_vm.process_status_executed_detail_format",
                    pending.Description, Shorten(result.Replace('\n', ' '), 160));
            await LoadAsync(message);
        }
        catch (Exception ex) when (ex is RemoteProcessException or IOException or OperationCanceledException or ObjectDisposedException)
        {
            if (_disposed) return;
            var message = ex is OperationCanceledException ? Localization.TCurrent("i18n.terminal_vm.process_status_action_canceled") : ex.Message;
            _dispatch(() =>
            {
                if (_disposed) return;
                ErrorMessage = message;
                StatusMessage = Localization.TCurrent("i18n.terminal_vm.process_status_action_failed");
                IsLoading = false;
            });
        }
    }

    [RelayCommand]
    private void CancelConfirm()
    {
        _pending = null;
        IsConfirming = false;
        StatusMessage = Localization.TCurrent("i18n.terminal_vm.process_status_action_canceled_confirmed");
    }

    public void ReportStatus(string message)
    {
        ErrorMessage = string.Empty;
        StatusMessage = message;
    }

    public void ReportError(string message)
    {
        ErrorMessage = message;
        StatusMessage = Localization.TCurrent("i18n.terminal_vm.process_status_hint");
    }

    private static string Shorten(string text, int max)
    {
        var singleLine = text.Replace('\n', ' ').Replace('\r', ' ');
        return singleLine.Length <= max ? singleLine : singleLine[..max] + "…";
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _pending = null;
        ++_refreshGeneration;
        CancelRefresh();
    }
}
