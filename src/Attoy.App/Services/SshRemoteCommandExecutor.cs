using System.Text;
using Attoy.Protocols.Ssh;
using Attoy.Remote;

namespace Attoy.App.Services;

/// <summary>Executes one fixed command over SSH and collects bounded output plus exit status.</summary>
public sealed class SshRemoteCommandExecutor : IRemoteCommandExecutor
{
    private readonly ISshSession _session;

    public SshRemoteCommandExecutor(ISshSession session) =>
        _session = session ?? throw new ArgumentNullException(nameof(session));

    public async Task<RemoteCommandResult> RunAsync(string command, int maxOutputBytes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (maxOutputBytes <= 0) throw new ArgumentOutOfRangeException(nameof(maxOutputBytes));

        using var process = await _session.OpenExecAsync(command, cancellationToken).ConfigureAwait(false);
        using var cancelRegistration = cancellationToken.Register(static state =>
        {
            try { ((SshExecProcess)state!).Dispose(); } catch (Exception) { }
        }, process);
        // Fixed commands never read stdin; send EOF so servers that pump the channel
        // into the process stdin do not keep the exec request alive after exit.
        try { process.WriteEof(); } catch (Exception) { }

        using var output = new MemoryStream();
        var buffer = new byte[8192];
        var truncated = false;
        try
        {
            while (true)
            {
                int read;
                try
                {
                    read = await process.StandardOutput.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
                {
                    if (cancellationToken.IsCancellationRequested)
                        throw new OperationCanceledException(cancellationToken);
                    throw;
                }
                if (read <= 0) break;
                if (output.Length + read > maxOutputBytes)
                {
                    var room = (int)Math.Max(0, maxOutputBytes - output.Length);
                    if (room > 0) output.Write(buffer, 0, room);
                    truncated = true;
                    try { process.Dispose(); } catch (Exception) { }
                    break;
                }
                output.Write(buffer, 0, read);
            }

            if (truncated)
            {
                return new RemoteCommandResult(-1, Encoding.UTF8.GetString(output.ToArray()),
                    process.StandardError, true);
            }

            int exitCode;
            try
            {
                exitCode = await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
            {
                if (cancellationToken.IsCancellationRequested)
                    throw new OperationCanceledException(cancellationToken);
                throw;
            }
            return new RemoteCommandResult(exitCode, Encoding.UTF8.GetString(output.ToArray()), process.StandardError, false);
        }
        finally
        {
            try { process.WriteEof(); } catch (Exception) { }
        }
    }
}
