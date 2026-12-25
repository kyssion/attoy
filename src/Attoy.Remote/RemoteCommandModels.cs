namespace Attoy.Remote;

/// <summary>Bounded result of one fixed remote command.</summary>
public sealed record RemoteCommandResult(int ExitCode, string StandardOutput, string StandardError, bool Truncated)
{
    public bool Success => !Truncated && ExitCode == 0;

    public string CombinedOutput
    {
        get
        {
            var parts = new[] { StandardOutput?.Trim(), StandardError?.Trim() }
                .Where(part => !string.IsNullOrEmpty(part))
                .ToArray();
            return string.Join("\n", parts);
        }
    }
}

/// <summary>Runs a fixed remote command and collects bounded stdout/stderr and exit status.</summary>
public interface IRemoteCommandExecutor
{
    Task<RemoteCommandResult> RunAsync(string command, int maxOutputBytes, CancellationToken cancellationToken = default);
}

public enum RemoteProcessErrorKind
{
    Failed,
    Malformed,
    TooLarge,
}

public sealed class RemoteProcessException : Exception
{
    public RemoteProcessException(RemoteProcessErrorKind kind, string message, Exception? inner = null) : base(message, inner) =>
        Kind = kind;

    public RemoteProcessErrorKind Kind { get; }
}
