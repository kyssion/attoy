using System.Text;
using Attoy.Remote;

namespace Attoy.App.Services;

public enum AiBackgroundTaskState
{
    Running,
    Completed,
    Failed,
    Stopped,
}

public sealed record AiBackgroundTaskPollResult(
    string Id,
    string State,
    bool IsRunning,
    int OutputLength,
    int Offset,
    string Output,
    int NextOffset,
    bool HasMore,
    bool Truncated,
    string? Error);

public sealed class AiBackgroundTask
{
    public string Id { get; init; } = string.Empty;
    public string Command { get; init; } = string.Empty;
    public DateTimeOffset StartedAt { get; init; }
    internal AiBackgroundTaskState State { get; set; } = AiBackgroundTaskState.Running;
    internal StringBuilder Output { get; } = new();
    internal bool Truncated { get; set; }
    internal string? Error { get; set; }
    internal CancellationTokenSource Cts { get; } = new();
    internal Task RunTask { get; set; } = Task.CompletedTask;
}

/// <summary>
/// Bounded background exec tasks for the AI terminal tools. A task streams output
/// through the owning SSH exec channel until it ends, fails or is stopped; closing
/// the AI window disposes the manager and cancels all task channels.
/// </summary>
public sealed class AiBackgroundTaskManager : IDisposable
{
    public const int MaxRunningTasks = 8;
    public const int OutputLimit = 64 * 1024;
    public const int MaxLineBytes = 16384;

    private readonly object _sync = new();
    private readonly Dictionary<string, AiBackgroundTask> _tasks = new(StringComparer.Ordinal);
    private int _nextId;
    private bool _disposed;

    public AiBackgroundTask Start(IRemoteCommandRunner runner, string command)
    {
        ArgumentNullException.ThrowIfNull(runner);
        AiBackgroundTask task;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var running = _tasks.Values.Count(item => item.State == AiBackgroundTaskState.Running);
            if (running >= MaxRunningTasks)
                throw new InvalidOperationException(Localization.FormatCurrent("i18n.service.ai_background.max_tasks", MaxRunningTasks));
            task = new AiBackgroundTask
            {
                Id = "task_" + (++_nextId).ToString(System.Globalization.CultureInfo.InvariantCulture),
                Command = command,
                StartedAt = DateTimeOffset.Now,
            };
            _tasks[task.Id] = task;
        }
        task.RunTask = RunAsync(task, runner, command);
        return task;
    }

    public bool TryGet(string id, out AiBackgroundTask task)
    {
        lock (_sync) return _tasks.TryGetValue(id, out task!);
    }

    public IReadOnlyList<AiBackgroundTask> List()
    {
        lock (_sync) return _tasks.Values.OrderBy(task => task.Id, StringComparer.Ordinal).ToList();
    }

    public AiBackgroundTaskPollResult? Poll(string id, int offset, int maxChars)
    {
        if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
        if (maxChars is < 1 or > 8000) throw new ArgumentOutOfRangeException(nameof(maxChars));
        lock (_sync)
        {
            if (!_tasks.TryGetValue(id, out var task)) return null;
            var text = task.Output.ToString();
            if (offset > text.Length) offset = text.Length;
            var take = Math.Min(maxChars, text.Length - offset);
            var chunk = text.Substring(offset, take);
            var next = offset + take;
            return new AiBackgroundTaskPollResult(
                task.Id,
                task.State.ToString(),
                task.State == AiBackgroundTaskState.Running,
                text.Length,
                offset,
                chunk,
                next,
                next < text.Length,
                task.Truncated,
                task.Error);
        }
    }

    public bool Stop(string id)
    {
        lock (_sync)
        {
            if (!_tasks.TryGetValue(id, out var task)) return false;
            if (task.State != AiBackgroundTaskState.Running) return false;
            task.State = AiBackgroundTaskState.Stopped;
            try { task.Cts.Cancel(); } catch (Exception) { }
            return true;
        }
    }

    private async Task RunAsync(AiBackgroundTask task, IRemoteCommandRunner runner, string command)
    {
        try
        {
            await runner.StreamAsync(command, MaxLineBytes, line =>
            {
                lock (_sync)
                {
                    if (task.State != AiBackgroundTaskState.Running) return false;
                    var remaining = OutputLimit - task.Output.Length;
                    if (remaining <= 0)
                    {
                        task.Truncated = true;
                        return false;
                    }
                    var text = line.Replace("\r", string.Empty) + "\n";
                    if (text.Length > remaining)
                    {
                        task.Output.Append(text[..remaining]);
                        task.Truncated = true;
                        return false;
                    }
                    task.Output.Append(text);
                    return true;
                }
            }, task.Cts.Token);
            lock (_sync)
            {
                if (task.State == AiBackgroundTaskState.Running)
                    task.State = AiBackgroundTaskState.Completed;
            }
        }
        catch (OperationCanceledException)
        {
            lock (_sync)
            {
                if (task.State == AiBackgroundTaskState.Running)
                    task.State = AiBackgroundTaskState.Stopped;
            }
        }
        catch (Exception ex)
        {
            lock (_sync)
            {
                if (task.State == AiBackgroundTaskState.Running)
                {
                    task.State = AiBackgroundTaskState.Failed;
                    task.Error = ex.Message;
                }
            }
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var task in _tasks.Values)
            {
                if (task.State != AiBackgroundTaskState.Running) continue;
                task.State = AiBackgroundTaskState.Stopped;
                try { task.Cts.Cancel(); } catch (Exception) { }
            }
        }
    }
}
