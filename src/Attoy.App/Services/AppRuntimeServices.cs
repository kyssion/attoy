using Attoy.Infrastructure.Logging;

namespace Attoy.App.Services;

/// <summary>Domain event bus used to decouple UI pages from long-lived session/task lifecycles.</summary>
public sealed class AppEventBus
{
    private readonly object _sync = new();
    private readonly Dictionary<Type, List<Delegate>> _handlers = [];

    public IDisposable Subscribe<TEvent>(Action<TEvent> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        lock (_sync)
        {
            if (!_handlers.TryGetValue(typeof(TEvent), out var list))
            {
                list = [];
                _handlers[typeof(TEvent)] = list;
            }
            list.Add(handler);
        }
        return new Subscription(this, typeof(TEvent), handler);
    }

    public void Publish<TEvent>(TEvent message)
    {
        Delegate[] handlers;
        lock (_sync)
        {
            if (!_handlers.TryGetValue(typeof(TEvent), out var list) || list.Count == 0) return;
            handlers = list.ToArray();
        }
        foreach (var handler in handlers)
        {
            try { ((Action<TEvent>)handler)(message); }
            catch (Exception ex) { AppLog.RecordException("events", ex); }
        }
    }

    private void Remove(Type type, Delegate handler)
    {
        lock (_sync)
        {
            if (!_handlers.TryGetValue(type, out var list)) return;
            list.Remove(handler);
            if (list.Count == 0) _handlers.Remove(type);
        }
    }

    private sealed class Subscription(AppEventBus bus, Type type, Delegate handler) : IDisposable
    {
        private bool _disposed;
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            bus.Remove(type, handler);
        }
    }
}

public sealed record AppSessionEvent(string SessionKey, string Kind, string Title);

public sealed record AppSettingChangedEvent(string Key);

public sealed record AppDataChangedEvent(string Reason);

public sealed record AppTaskChangedEvent(
    string Name, string Status, int ActiveCount, int CompletedCount, int FailedCount,
    int QueuedCount = 0, Guid TaskId = default, string Error = "");

/// <summary>Unified cancellation registry and bounded scheduler for background work owned by the app runtime.</summary>
public sealed record AppBackgroundTaskRecord(string Name, string Status, long DurationMs, string Error, DateTimeOffset FinishedAt);

public sealed record AppBackgroundTaskSnapshot(
    Guid Id, string Name, string Status, DateTimeOffset StartedAt, long ElapsedMs,
    double? Progress, int Priority);

public enum AppBackgroundTaskPriority
{
    Low = -1,
    Normal = 0,
    High = 1,
}

public sealed class AppBackgroundTasks : IDisposable
{
    private readonly object _sync = new();
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Dictionary<Guid, Entry> _active = [];
    private readonly List<Entry> _pending = [];
    private readonly List<AppBackgroundTaskRecord> _history = [];
    private int _completed;
    private int _failed;
    private bool _disposed;
    private int _maxConcurrency = Math.Max(2, Math.Min(4, Environment.ProcessorCount));

    private sealed class Entry
    {
        public Guid Id { get; init; }
        public string Name { get; init; } = string.Empty;
        public CancellationTokenSource Cts { get; init; } = null!;
        public Func<CancellationToken, IProgress<double>, Task> Work { get; init; } = null!;
        public TaskCompletionSource<bool> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public System.Diagnostics.Stopwatch Stopwatch { get; } = new();
        public DateTimeOffset StartedAt { get; init; } = DateTimeOffset.UtcNow;
        public int Priority { get; init; }
        public double? Progress { get; set; }
    }

    private sealed class TaskProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }

    public event Action? Changed;
    public IReadOnlyList<AppBackgroundTaskRecord> History { get { lock (_sync) return _history.ToList(); } }
    public AppBackgroundTaskRecord? LastTask { get { lock (_sync) return _history.Count == 0 ? null : _history[^1]; } }
    public int ActiveCount { get { lock (_sync) return _active.Count; } }
    public int QueuedCount { get { lock (_sync) return _pending.Count; } }
    public int MaxConcurrency
    {
        get { lock (_sync) return _maxConcurrency; }
        set
        {
            var clamped = Math.Clamp(value, 1, 64);
            bool changed;
            lock (_sync)
            {
                changed = _maxConcurrency != clamped;
                _maxConcurrency = clamped;
                if (changed) changed = PumpLocked() || changed;
            }
            if (changed) Changed?.Invoke();
        }
    }
    public string ActiveTaskName { get { lock (_sync) return _active.Values.FirstOrDefault()?.Name ?? string.Empty; } }
    public IReadOnlyList<AppBackgroundTaskSnapshot> ActiveTasks
    {
        get
        {
            lock (_sync)
                return _active.Values.Select(SnapshotLocked).OrderByDescending(entry => entry.Priority)
                    .ThenBy(entry => entry.StartedAt).ToList();
        }
    }
    public IReadOnlyList<AppBackgroundTaskSnapshot> QueuedTasks
    {
        get
        {
            lock (_sync)
                return _pending.Select(entry => new AppBackgroundTaskSnapshot(
                    entry.Id, entry.Name, "queued", entry.StartedAt, 0, entry.Progress, entry.Priority)).ToList();
        }
    }
    public int CompletedCount => Volatile.Read(ref _completed);
    public int FailedCount => Volatile.Read(ref _failed);
    public string LastError { get; private set; } = string.Empty;
    public bool IsShuttingDown => _shutdown.IsCancellationRequested;

    private static AppBackgroundTaskSnapshot SnapshotLocked(Entry entry) =>
        new(entry.Id, entry.Name, "running", entry.StartedAt, entry.Stopwatch.ElapsedMilliseconds, entry.Progress, entry.Priority);

    public Task RunAsync(string name, Func<CancellationToken, Task> work, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(work);
        return Enqueue(name, (token, _) => work(token), timeout, (int)AppBackgroundTaskPriority.Normal);
    }

    public Task RunAsync(string name, Func<CancellationToken, IProgress<double>, Task> work, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(work);
        return Enqueue(name, work, timeout, (int)AppBackgroundTaskPriority.Normal);
    }

    public Task ScheduleAsync(string name, Func<CancellationToken, Task> work, AppBackgroundTaskPriority priority,
        TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(work);
        return Enqueue(name, (token, _) => work(token), timeout, (int)priority);
    }

    public Task ScheduleAsync(string name, Func<CancellationToken, IProgress<double>, Task> work, AppBackgroundTaskPriority priority,
        TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(work);
        return Enqueue(name, work, timeout, (int)priority);
    }

    private Task Enqueue(string name, Func<CancellationToken, IProgress<double>, Task> work, TimeSpan? timeout, int priority)
    {
        Entry entry;
        bool changed;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_shutdown.IsCancellationRequested)
                return Task.FromCanceled(_shutdown.Token);
            var cts = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
            if (timeout is { } limit && limit > TimeSpan.Zero) cts.CancelAfter(limit);
            entry = new Entry
            {
                Id = Guid.NewGuid(),
                Name = string.IsNullOrWhiteSpace(name) ? "task" : name,
                Cts = cts,
                Work = work,
                Priority = priority,
            };
            InsertPendingLocked(entry);
            changed = PumpLocked();
        }
        if (changed) Changed?.Invoke();
        return entry.Completion.Task;
    }

    private void InsertPendingLocked(Entry entry)
    {
        var index = 0;
        while (index < _pending.Count && _pending[index].Priority >= entry.Priority) index++;
        _pending.Insert(index, entry);
    }

    private bool PumpLocked()
    {
        var changed = false;
        while (_active.Count < _maxConcurrency && _pending.Count > 0)
        {
            var entry = _pending[0];
            _pending.RemoveAt(0);
            if (entry.Cts.IsCancellationRequested)
            {
                AddHistoryLocked(entry.Name, "canceled", 0, string.Empty);
                entry.Cts.Dispose();
                entry.Completion.TrySetResult(true);
                changed = true;
                continue;
            }
            _active[entry.Id] = entry;
            entry.Stopwatch.Start();
            _ = ExecuteAsync(entry);
            changed = true;
        }
        return changed;
    }

    private async Task ExecuteAsync(Entry entry)
    {
        await Task.Yield();
        var status = "completed";
        var error = string.Empty;
        try
        {
            await entry.Work(entry.Cts.Token, new TaskProgress(value => ReportProgress(entry.Id, value)));
            Interlocked.Increment(ref _completed);
        }
        catch (OperationCanceledException)
        {
            status = "canceled";
        }
        catch (Exception ex)
        {
            status = "failed";
            error = ex.Message;
            LastError = string.IsNullOrWhiteSpace(entry.Name) ? ex.Message : $"{entry.Name}: {ex.Message}";
            Interlocked.Increment(ref _failed);
            AppLog.RecordException("background", ex);
        }
        finally
        {
            bool changed;
            lock (_sync)
            {
                _active.Remove(entry.Id);
                AddHistoryLocked(entry.Name, status, entry.Stopwatch.ElapsedMilliseconds, error);
                try { entry.Cts.Dispose(); } catch (ObjectDisposedException) { }
                changed = PumpLocked();
            }
            Changed?.Invoke();
            entry.Completion.TrySetResult(true);
        }
    }

    private void AddHistoryLocked(string name, string status, long durationMs, string error)
    {
        _history.Add(new AppBackgroundTaskRecord(name, status, durationMs, error, DateTimeOffset.UtcNow));
        if (_history.Count > 50) _history.RemoveAt(0);
    }

    public void ReportProgress(Guid id, double progress)
    {
        var changed = false;
        lock (_sync)
        {
            if (_active.TryGetValue(id, out var entry))
            {
                entry.Progress = Math.Clamp(progress, 0, 1);
                changed = true;
            }
        }
        if (changed) Changed?.Invoke();
    }

    public bool Cancel(Guid id) => CancelWhere(entry => entry.Id == id) > 0;

    public int Cancel(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return 0;
        return CancelWhere(entry => string.Equals(entry.Name, name, StringComparison.Ordinal));
    }

    private int CancelWhere(Func<Entry, bool> predicate)
    {
        var cancelled = 0;
        var pendingChanged = false;
        lock (_sync)
        {
            foreach (var entry in _active.Values.Where(predicate).ToList())
            {
                try { entry.Cts.Cancel(); } catch (ObjectDisposedException) { }
                cancelled++;
            }
            for (var i = _pending.Count - 1; i >= 0; i--)
            {
                var entry = _pending[i];
                if (!predicate(entry)) continue;
                _pending.RemoveAt(i);
                try { entry.Cts.Cancel(); } catch (ObjectDisposedException) { }
                AddHistoryLocked(entry.Name, "canceled", 0, string.Empty);
                try { entry.Cts.Dispose(); } catch (ObjectDisposedException) { }
                entry.Completion.TrySetResult(true);
                cancelled++;
                pendingChanged = true;
            }
            if (pendingChanged) PumpLocked();
        }
        if (cancelled > 0) Changed?.Invoke();
        return cancelled;
    }

    public void CancelAll()
    {
        var any = false;
        lock (_sync)
        {
            foreach (var entry in _active.Values.ToList())
            {
                try { entry.Cts.Cancel(); } catch (ObjectDisposedException) { }
                any = true;
            }
            if (_pending.Count > 0)
            {
                foreach (var entry in _pending)
                {
                    try { entry.Cts.Cancel(); } catch (ObjectDisposedException) { }
                    AddHistoryLocked(entry.Name, "canceled", 0, string.Empty);
                    try { entry.Cts.Dispose(); } catch (ObjectDisposedException) { }
                    entry.Completion.TrySetResult(true);
                }
                _pending.Clear();
                any = true;
            }
        }
        if (any) Changed?.Invoke();
    }

    public void Dispose()
    {
        bool dispose;
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            dispose = true;
        }
        if (!dispose) return;
        try { _shutdown.Cancel(); } catch (ObjectDisposedException) { }
        CancelAll();
        _shutdown.Dispose();
    }
}
