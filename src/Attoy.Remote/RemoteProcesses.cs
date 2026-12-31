using System.Globalization;
using Attoy.Core.I18n;

namespace Attoy.Remote;

public enum RemoteProcessSignal
{
    Terminate,
    Kill,
    Hangup,
}

/// <summary>One row of the remote process table.</summary>
public sealed record RemoteProcessInfo(
    int Pid,
    int ParentPid,
    string User,
    string State,
    double CpuPercent,
    double MemoryPercent,
    ulong ResidentBytes,
    ulong VirtualBytes,
    string Elapsed,
    string Command)
{
    public string Key => Pid.ToString(CultureInfo.InvariantCulture);
}

/// <summary>
/// Fixed remote process commands. Only validated integer PIDs and nice values are
/// interpolated; no user text can reach the remote shell.
/// </summary>
public static class RemoteProcessCommands
{
    public const int MaxOutputBytes = 1 << 20;
    public const int MaxProcesses = 500;
    public const string OwnMarker = "ps -e -o pid= -o ppid=";

    public const string ListCommand =
        "LC_ALL=C ps -e -o pid= -o ppid= -o user= -o stat= -o pcpu= -o pmem= -o rss= -o vsz= -o etime= -o args= 2>&1 | head -n 501 # attoy-process-list";

    public static bool IsActionPid(int pid) => pid >= 2;

    public static bool IsValidNice(int nice) => nice is >= -20 and <= 19;

    public static string SignalCommand(int pid, RemoteProcessSignal signal)
    {
        if (!IsActionPid(pid))
            throw new ArgumentOutOfRangeException(nameof(pid), "refusing to signal PID 0 or 1");
        if (!Enum.IsDefined(signal))
            throw new ArgumentOutOfRangeException(nameof(signal));
        var name = signal switch
        {
            RemoteProcessSignal.Kill => "KILL",
            RemoteProcessSignal.Hangup => "HUP",
            _ => "TERM",
        };
        return $"kill -{name} {pid.ToString(CultureInfo.InvariantCulture)} 2>&1 # attoy-process-action";
    }

    public static string ReniceCommand(int pid, int nice)
    {
        if (!IsActionPid(pid))
            throw new ArgumentOutOfRangeException(nameof(pid), "refusing to renice PID 0 or 1");
        if (!IsValidNice(nice))
            throw new ArgumentOutOfRangeException(nameof(nice), "nice must be between -20 and 19");
        return $"renice {nice.ToString(CultureInfo.InvariantCulture)} -p {pid.ToString(CultureInfo.InvariantCulture)} 2>&1 # attoy-process-action";
    }
}

public static class RemoteProcessParser
{
    private const int MaxCommandChars = 500;
    private const int MaxFieldChars = 128;

    public static IReadOnlyList<RemoteProcessInfo> Parse(string output)
    {
        var result = new List<RemoteProcessInfo>();
        var firstBad = string.Empty;
        var sawLine = false;
        if (string.IsNullOrEmpty(output)) return result;
        foreach (var raw in output.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            sawLine = true;
            if (!TryParseLine(line, out var process))
            {
                if (firstBad.Length == 0) firstBad = line.Length > 160 ? line[..160] + "…" : line;
                continue;
            }
            if (IsOwnPipeline(process.Command)) continue;
            result.Add(process);
            if (result.Count >= RemoteProcessCommands.MaxProcesses) break;
        }
        if (result.Count == 0 && sawLine)
            throw new RemoteProcessException(RemoteProcessErrorKind.Malformed,
                Localization.FormatCurrent("i18n.remote.process_list_parse_failed",
                    firstBad.Length == 0 ? Localization.TCurrent("i18n.remote.process_list_no_recognizable_line") : firstBad));
        return result;
    }

    private static bool IsOwnPipeline(string command) =>
        command.Contains(RemoteProcessCommands.OwnMarker, StringComparison.Ordinal) ||
        command.Contains("# attoy-process-list", StringComparison.Ordinal) ||
        command.StartsWith("head -n 501", StringComparison.Ordinal) ||
        command.StartsWith("LC_ALL=C ps ", StringComparison.Ordinal);

    private static bool TryParseLine(string line, out RemoteProcessInfo process)
    {
        process = null!;
        var fields = new string[9];
        var index = 0;
        for (var field = 0; field < fields.Length; field++)
        {
            while (index < line.Length && line[index] is ' ' or '\t') index++;
            if (index >= line.Length) return false;
            var start = index;
            while (index < line.Length && line[index] is not (' ' or '\t')) index++;
            fields[field] = line[start..index];
        }
        while (index < line.Length && line[index] is ' ' or '\t') index++;
        var command = line[index..].Trim();
        if (command.Length > MaxCommandChars)
            command = command[..MaxCommandChars] + "…";
        if (!int.TryParse(fields[0], NumberStyles.None, CultureInfo.InvariantCulture, out var pid) || pid <= 0) return false;
        if (!int.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out var ppid) || ppid < 0) return false;
        if (fields[2].Length is 0 or > MaxFieldChars || fields[2].Any(char.IsControl)) return false;
        if (fields[3].Length is 0 or > 16 || fields[3].Any(char.IsControl)) return false;
        if (!TryParseNonNegativeDouble(fields[4], out var cpu)) return false;
        if (!TryParseNonNegativeDouble(fields[5], out var memory)) return false;
        if (!ulong.TryParse(fields[6], NumberStyles.None, CultureInfo.InvariantCulture, out var rssKiB) ||
            rssKiB > ulong.MaxValue >> 10) return false;
        if (!ulong.TryParse(fields[7], NumberStyles.None, CultureInfo.InvariantCulture, out var vszKiB) ||
            vszKiB > ulong.MaxValue >> 10) return false;
        if (fields[8].Length is 0 or > 64 || fields[8].Any(char.IsControl)) return false;
        process = new RemoteProcessInfo(
            pid,
            ppid,
            fields[2],
            fields[3],
            cpu,
            memory,
            rssKiB << 10,
            vszKiB << 10,
            fields[8],
            command);
        return true;
    }

    private static bool TryParseNonNegativeDouble(string text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
        double.IsFinite(value) && value >= 0;
}

/// <summary>Process list and guarded actions over a fixed-command executor.</summary>
public sealed class RemoteProcessClient
{
    private readonly IRemoteCommandExecutor _executor;

    public RemoteProcessClient(IRemoteCommandExecutor executor) =>
        _executor = executor ?? throw new ArgumentNullException(nameof(executor));

    public async Task<IReadOnlyList<RemoteProcessInfo>> ListProcessesAsync(CancellationToken cancellationToken = default)
    {
        var result = await _executor.RunAsync(RemoteProcessCommands.ListCommand, RemoteProcessCommands.MaxOutputBytes, cancellationToken)
            .ConfigureAwait(false);
        if (result.Truncated)
            throw new RemoteProcessException(RemoteProcessErrorKind.TooLarge, Localization.TCurrent("i18n.remote.process_list_output_too_large"));
        if (!result.Success) throw Failure(Localization.TCurrent("i18n.remote.read_process_list_failed"), result);
        return RemoteProcessParser.Parse(result.StandardOutput);
    }

    public async Task<string> SignalAsync(int pid, RemoteProcessSignal signal, CancellationToken cancellationToken = default)
    {
        var command = RemoteProcessCommands.SignalCommand(pid, signal);
        var result = await _executor.RunAsync(command, 64 * 1024, cancellationToken).ConfigureAwait(false);
        return EnsureSuccess(Localization.FormatCurrent("i18n.remote.signal_pid_failed", pid, SignalName(signal)), result);
    }

    public async Task<string> ReniceAsync(int pid, int nice, CancellationToken cancellationToken = default)
    {
        var command = RemoteProcessCommands.ReniceCommand(pid, nice);
        var result = await _executor.RunAsync(command, 64 * 1024, cancellationToken).ConfigureAwait(false);
        return EnsureSuccess(Localization.FormatCurrent("i18n.remote.renice_pid_failed", pid), result);
    }

    private static string SignalName(RemoteProcessSignal signal) => signal switch
    {
        RemoteProcessSignal.Kill => "SIGKILL",
        RemoteProcessSignal.Hangup => "SIGHUP",
        _ => "SIGTERM",
    };

    private static string EnsureSuccess(string prefix, RemoteCommandResult result)
    {
        if (result.Truncated)
            throw new RemoteProcessException(RemoteProcessErrorKind.TooLarge, Localization.FormatCurrent("i18n.remote.action_output_too_large", prefix));
        if (!result.Success) throw Failure(prefix, result);
        var message = result.CombinedOutput;
        return message.Length == 0 ? "成功" : message;
    }

    private static RemoteProcessException Failure(string prefix, RemoteCommandResult result)
    {
        var text = result.CombinedOutput;
        var line = text.Length == 0 ? Localization.FormatCurrent("i18n.remote.exit_code", result.ExitCode) : text.Split('\n', 2)[0].Trim();
        if (line.Length > 300) line = line[..300] + "…";
        return new RemoteProcessException(RemoteProcessErrorKind.Failed, Localization.FormatCurrent("i18n.remote.action_failed_with_detail", prefix, line));
    }
}
