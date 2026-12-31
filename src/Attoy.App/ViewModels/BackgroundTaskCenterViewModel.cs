using System.Collections.ObjectModel;
using Attoy.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Attoy.App.ViewModels;

/// <summary>Global background-task indicator backed by AppBackgroundTasks for the main status bar.</summary>
public sealed partial class BackgroundTaskCenterViewModel : ObservableObject, IDisposable
{
    private readonly AppBackgroundTasks _tasks;
    private readonly Action _openMonitor;
    private readonly Action<Action> _dispatch;
    private bool _disposed;

    public BackgroundTaskCenterViewModel(AppBackgroundTasks tasks, Action openMonitor, Action<Action>? dispatch = null)
    {
        _tasks = tasks ?? throw new ArgumentNullException(nameof(tasks));
        _openMonitor = openMonitor;
        _dispatch = dispatch ?? (action =>
        {
            if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) action();
            else Avalonia.Threading.Dispatcher.UIThread.Post(action);
        });
        _tasks.Changed += OnTasksChanged;
    }

    public ObservableCollection<AppBackgroundTaskRecord> RecentTasks { get; } = [];
    public ObservableCollection<AppBackgroundTaskSnapshot> ActiveTasks { get; } = [];
    public ObservableCollection<AppBackgroundTaskSnapshot> QueuedTasks { get; } = [];
    public int ActiveCount => _tasks.ActiveCount;
    public int QueuedCount => _tasks.QueuedCount;
    public int CompletedCount => _tasks.CompletedCount;
    public int FailedCount => _tasks.FailedCount;
    public bool HasActive => ActiveCount > 0;
    public bool HasQueued => QueuedCount > 0;
    public bool HasRecent => RecentTasks.Count > 0;
    public string Summary => ActiveCount > 0
        ? Localization.FormatCurrent("tasks.summary_active_format", ActiveCount, CompletedCount, FailedCount)
        : Localization.FormatCurrent("tasks.summary_idle_format", CompletedCount, FailedCount);
    public string LastError => _tasks.LastError;

    private void OnTasksChanged()
    {
        if (_disposed) return;
        _dispatch(Refresh);
    }

    public void Refresh()
    {
        ActiveTasks.Clear();
        foreach (var task in _tasks.ActiveTasks) ActiveTasks.Add(task);
        QueuedTasks.Clear();
        foreach (var task in _tasks.QueuedTasks) QueuedTasks.Add(task);
        RecentTasks.Clear();
        foreach (var record in _tasks.History.Reverse().Take(8)) RecentTasks.Add(record);
        OnPropertyChanged(nameof(ActiveCount));
        OnPropertyChanged(nameof(QueuedCount));
        OnPropertyChanged(nameof(CompletedCount));
        OnPropertyChanged(nameof(FailedCount));
        OnPropertyChanged(nameof(HasActive));
        OnPropertyChanged(nameof(HasQueued));
        OnPropertyChanged(nameof(HasRecent));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(LastError));
    }

    public void NotifyLocalizationChanged()
    {
        OnPropertyChanged(nameof(Summary));
    }

    [RelayCommand]
    private void Open() => _openMonitor();

    [RelayCommand]
    private void CancelAll()
    {
        _tasks.CancelAll();
        Refresh();
    }

    [RelayCommand]
    private void CancelTask(Guid id)
    {
        _tasks.Cancel(id);
        Refresh();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _tasks.Changed -= OnTasksChanged;
    }
}
