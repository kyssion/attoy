using Attoy.Core.I18n;

namespace Attoy.Remote;

/// <summary>Streams one fixed remote command line by line (implemented over SSH exec).</summary>
public interface IRemoteCommandRunner
{
    Task StreamAsync(string command, int maxLineBytes, Func<string, bool> onLine, CancellationToken cancellationToken = default);
}

/// <summary>
/// Owns one remote monitor command stream. A reading is only emitted after two complete
/// counter lines arrive; cancelled runs propagate <see cref="OperationCanceledException"/> and
/// stalled streams fail with <see cref="RemoteStatsTimeoutException"/>.
/// </summary>
public sealed class RemoteStatsSession
{
    private readonly IRemoteCommandRunner _runner;
    private readonly int _intervalSeconds;
    private readonly TimeSpan _firstReadingTimeout;
    private readonly TimeSpan _stallTimeout;

    public RemoteStatsSession(
        IRemoteCommandRunner runner,
        int intervalSeconds = 2,
        TimeSpan? firstReadingTimeout = null,
        TimeSpan? stallTimeout = null)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _intervalSeconds = RemoteStatsCommand.IsValidInterval(intervalSeconds) ? intervalSeconds : 2;
        _firstReadingTimeout = firstReadingTimeout ?? TimeSpan.FromSeconds(12);
        _stallTimeout = stallTimeout ?? TimeSpan.FromSeconds(Math.Max(intervalSeconds + 10, 12));
    }

    public int IntervalSeconds => _intervalSeconds;
    public string Command => RemoteStatsCommand.Build(_intervalSeconds);

    public event Action<RemoteStatsSample>? SampleReceived;

    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        var decoder = new RemoteStatsDecoder();
        var command = RemoteStatsCommand.Build(_intervalSeconds);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_firstReadingTimeout);
        var receivedSample = false;

        try
        {
            await _runner.StreamAsync(command, RemoteStatsCommand.DefaultMaxLineBytes, line =>
            {
                timeout.CancelAfter(_stallTimeout);
                if (!decoder.TryAccept(line, out var sample, out var error))
                    throw new RemoteStatsException(error ?? Localization.TCurrent("i18n.remote.stats_sampling_failed"));
                if (sample is not null)
                {
                    receivedSample = true;
                    SampleReceived?.Invoke(sample);
                }
                return true;
            }, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new RemoteStatsTimeoutException(receivedSample ? Localization.TCurrent("i18n.remote.stats_sample_timeout") : Localization.TCurrent("i18n.remote.stats_start_timeout"));
        }

        if (!receivedSample && !cancellationToken.IsCancellationRequested)
            throw new RemoteStatsException(Localization.TCurrent("i18n.remote.stats_command_ended_early"));
    }
}
