using Attoy.Core.Forwards;
using Attoy.Protocols.Ssh;

namespace Attoy.App.Services;

public enum ForwardState
{
    Stopped,
    Waiting,
    Starting,
    Running,
    Failed,
}

public sealed record ForwardRuntimeInfo(
    string RuleId,
    ForwardState State,
    string Error = "",
    ForwardStats? Stats = null,
    int BoundPort = 0);

/// <summary>Owns running forward handles and keeps their lifecycle/stats separated from the UI.</summary>
public sealed class ForwardManager : IDisposable
{
    private sealed record RunningEntry(ForwardRule Rule, ISshSession Session, SshForwardHandle Handle);

    private readonly object _gate = new();
    private readonly Dictionary<string, RunningEntry> _running = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ForwardRuntimeInfo> _states = new(StringComparer.Ordinal);

    public event Action<ForwardRuntimeInfo>? StateChanged;

    public ForwardRuntimeInfo GetInfo(string ruleId)
    {
        lock (_gate)
        {
            return _states.TryGetValue(ruleId, out var info) ? info : new ForwardRuntimeInfo(ruleId, ForwardState.Stopped);
        }
    }

    public async Task<ForwardRuntimeInfo> StartAsync(ForwardRule rule, ISshSession? session)
    {
        ArgumentNullException.ThrowIfNull(rule);
        Stop(rule.Id);
        if (session is null || !session.IsConnected)
        {
            MarkWaiting(rule.Id, Localization.TCurrent("i18n.service.forward.waiting_ssh"));
            return GetInfo(rule.Id);
        }
        Publish(new ForwardRuntimeInfo(rule.Id, ForwardState.Starting));
        try
        {
            var handle = rule.Type switch
            {
                ForwardType.Local => await session.StartLocalForwardAsync(rule.BindAddress, rule.BindPort, rule.TargetHost, rule.TargetPort),
                ForwardType.Remote => await session.StartRemoteForwardAsync(rule.BindAddress, rule.BindPort, rule.TargetHost, rule.TargetPort),
                ForwardType.Socks5 => await session.StartSocksForwardAsync(rule.BindAddress, rule.BindPort),
                ForwardType.HttpConnect => await session.StartHttpConnectForwardAsync(rule.BindAddress, rule.BindPort),
                _ => throw new NotSupportedException($"unsupported forward type: {rule.Type}"),
            };
            lock (_gate)
            {
                _running[rule.Id] = new RunningEntry(rule, session, handle);
            }
            var info = new ForwardRuntimeInfo(rule.Id, ForwardState.Running, "", handle.Stats, handle.BoundPort);
            Publish(info);
            return info;
        }
        catch (Exception ex)
        {
            var info = new ForwardRuntimeInfo(rule.Id, ForwardState.Failed, ex.Message);
            Publish(info);
            return info;
        }
    }

    public void MarkWaiting(string ruleId, string message)
    {
        StopInternal(ruleId);
        Publish(new ForwardRuntimeInfo(ruleId, ForwardState.Waiting, message));
    }

    public void Stop(string ruleId)
    {
        var hadState = false;
        lock (_gate) hadState = _states.ContainsKey(ruleId);
        if (StopInternal(ruleId) || hadState)
            Publish(new ForwardRuntimeInfo(ruleId, ForwardState.Stopped));
    }

    public void StopForSession(ISshSession session)
    {
        List<string> ids;
        lock (_gate)
        {
            ids = _running.Where(pair => ReferenceEquals(pair.Value.Session, session))
                .Select(pair => pair.Key)
                .ToList();
        }
        foreach (var id in ids) Stop(id);
    }

    private bool StopInternal(string ruleId)
    {
        RunningEntry? entry;
        lock (_gate)
        {
            if (_running.Remove(ruleId, out entry) == false) return false;
        }
        try { entry.Handle.Dispose(); } catch (Exception) { }
        return true;
    }

    private void Publish(ForwardRuntimeInfo info)
    {
        lock (_gate) _states[info.RuleId] = info;
        StateChanged?.Invoke(info);
    }

    public void Dispose()
    {
        List<RunningEntry> entries;
        lock (_gate)
        {
            entries = _running.Values.ToList();
            _running.Clear();
        }
        foreach (var entry in entries)
        {
            try { entry.Handle.Dispose(); } catch (Exception) { }
        }
    }
}
