using System.Text;
using Attoy.Protocols.Ssh;
using Attoy.Remote;

namespace Attoy.App.Services;

/// <summary>Streams one remote exec command over an authenticated SSH session for the resource monitor.</summary>
public sealed class SshRemoteCommandRunner : IRemoteCommandRunner
{
    private readonly ISshSession _session;

    public SshRemoteCommandRunner(ISshSession session) =>
        _session = session ?? throw new ArgumentNullException(nameof(session));

    public async Task StreamAsync(string command, int maxLineBytes, Func<string, bool> onLine, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(onLine);
        if (maxLineBytes <= 0) throw new ArgumentOutOfRangeException(nameof(maxLineBytes));

        using var process = await _session.OpenExecAsync(command, cancellationToken).ConfigureAwait(false);
        using var cancelRegistration = cancellationToken.Register(static state =>
        {
            try { ((SshExecProcess)state!).Dispose(); } catch (Exception) { }
        }, process);
        // Monitor commands do not read stdin; EOF prevents servers from keeping the
        // exec channel open while waiting for input.
        try { process.WriteEof(); } catch (Exception) { }

        var buffer = new byte[4096];
        var line = new MemoryStream(512);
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
                for (var i = 0; i < read; i++)
                {
                    var value = buffer[i];
                    if (value == (byte)'\n')
                    {
                        var text = DecodeLine(line);
                        line.SetLength(0);
                        if (!onLine(text)) return;
                    }
                    else
                    {
                        if (line.Length >= maxLineBytes)
                            throw new RemoteStatsException(Localization.FormatCurrent("i18n.service.ssh_runner.line_too_long", maxLineBytes));
                        line.WriteByte(value);
                    }
                }
            }
            if (line.Length > 0)
            {
                var text = DecodeLine(line);
                onLine(text);
            }
        }
        finally
        {
            try { process.WriteEof(); } catch (Exception) { }
        }
    }

    private static string DecodeLine(MemoryStream line)
    {
        if (line.Length > 0 && line.GetBuffer()[line.Length - 1] == (byte)'\r')
            line.SetLength(line.Length - 1);
        var bytes = line.GetBuffer();
        return Encoding.UTF8.GetString(bytes, 0, (int)line.Length);
    }
}
