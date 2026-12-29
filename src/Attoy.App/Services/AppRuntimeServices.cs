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

/// <summary>Unified cancellation registry for background work owned by the app runtime.</summary>
public sealed class AppBackgroundTasks : IDisposable
{
    private readonly object _sync = new();
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Dictionary<Guid, Entry> _active = [];
    private int _completed;
    private int _failed;
    private bool _disposed;

    private sealed class Entry(string name, CancellationTokenSource cts, Task task)
    {
        public string Name { get; } = name;
        public CancellationTokenSource Cts { get; } = cts;
        public Task Task { get; } = task;
    }

    public event Action? Changed;
    public int ActiveCount { get { lock (_sync) return _active.Count; } }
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
            var task = ExecuteAsync(id, name, cts, work);
            _active[id] = new Entry(string.IsNullOrWhiteSpace(name) ? "task" : name, cts, task);
            Changed?.Invoke();
            return task;
        }
    }

    private async Task ExecuteAsync(Guid id, string name, CancellationTokenSource cts, Func<CancellationToken, Task> work)
    {
        await Task.Yield();
        try
        {
            await work(cts.Token);
            Interlocked.Increment(ref _completed);
        }
        catch (OperationCanceledException)
        {
            // Cancellation is expected during shutdown/timeout.
        }
        catch (Exception ex)
        {
            LastError = string.IsNullOrWhiteSpace(name) ? ex.Message : $"{name}: {ex.Message}";
            Interlocked.Increment(ref _failed);
            AppLog.RecordException("background", ex);
        }
        finally
        {
            lock (_sync)
            {
                _active.Remove(id);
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
