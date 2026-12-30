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

public sealed record AppTaskChangedEvent(string Name, string Status, int ActiveCount, int CompletedCount, int FailedCount);

/// <summary>Unified cancellation registry for background work owned by the app runtime.</summary>
public sealed record AppBackgroundTaskRecord(string Name, string Status, long DurationMs, string Error, DateTimeOffset FinishedAt);

public sealed class AppBackgroundTasks : IDisposable
{
    private readonly object _sync = new();
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Dictionary<Guid, Entry> _active = [];
    private readonly List<AppBackgroundTaskRecord> _history = [];
    private int _completed;
    private int _failed;
    private bool _disposed;

    private sealed class Entry(string name, CancellationTokenSource cts, Task task)
    {
        public string Name { get; } = name;
        public CancellationTokenSource Cts { get; } = cts;
        public Task Task { get; } = task;
        public System.Diagnostics.Stopwatch Stopwatch { get; set; } = System.Diagnostics.Stopwatch.StartNew();
    }

    public event Action? Changed;
    public IReadOnlyList<AppBackgroundTaskRecord> History { get { lock (_sync) return _history.ToList(); } }
    public AppBackgroundTaskRecord? LastTask { get { lock (_sync) return _history.Count == 0 ? null : _history[^1]; } }
    public int ActiveCount { get { lock (_sync) return _active.Count; } }
    public string ActiveTaskName { get { lock (_sync) return _active.Values.FirstOrDefault()?.Name ?? string.Empty; } }
    public int CompletedCount => Volatile.Read(ref _completed);
    public int FailedCount => Volatile.Read(ref _failed);
    public string LastError { get; private set; } = string.Empty;
    public bool IsShuttingDown => _shutdown.IsCancellationRequested;

    public Task RunAsync(string name, Func<CancellationToken, Task> work, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(work);
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var cts = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
            if (timeout is { } limit && limit > TimeSpan.Zero) cts.CancelAfter(limit);
            var id = Guid.NewGuid();
            var displayName = string.IsNullOrWhiteSpace(name) ? "task" : name;
            var entry = new Entry(displayName, cts, null!);
            var task = ExecuteAsync(id, entry, cts, work);
            _active[id] = new Entry(displayName, cts, task) { Stopwatch = entry.Stopwatch };
            Changed?.Invoke();
            return task;
        }
    }

    private async Task ExecuteAsync(Guid id, Entry entry, CancellationTokenSource cts, Func<CancellationToken, Task> work)
    {
        await Task.Yield();
        var status = "completed";
        var error = string.Empty;
        try
        {
            await work(cts.Token);
            Interlocked.Increment(ref _completed);
        }
        catch (OperationCanceledException)
        {
            status = "canceled";
            // Cancellation is expected during shutdown/timeout.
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
            lock (_sync)
            {
                _active.Remove(id);
                _history.Add(new AppBackgroundTaskRecord(entry.Name, status, entry.Stopwatch.ElapsedMilliseconds, error, DateTimeOffset.UtcNow));
                if (_history.Count > 50) _history.RemoveAt(0);
                cts.Dispose();
            }
            Changed?.Invoke();
        }
    }

    public void CancelAll()
    {
        lock (_sync)
        {
            foreach (var entry in _active.Values.ToList())
            {
                try { entry.Cts.Cancel(); } catch (ObjectDisposedException) { }
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _shutdown.Cancel(); } catch (ObjectDisposedException) { }
        CancelAll();
        _shutdown.Dispose();
    }
}
