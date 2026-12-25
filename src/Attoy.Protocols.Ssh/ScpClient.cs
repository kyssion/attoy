using System.Text;

namespace Attoy.Protocols.Ssh;

/// <summary>
/// Minimal SCP protocol client (source/sink mode) over SSH exec channels.
/// Supports single-file upload/download; callers handle directory recursion by
/// walking entries. No resume support: an interrupted transfer fails explicitly.
/// </summary>
public sealed class ScpClient
{
    private readonly Func<string, CancellationToken, Task<SshExecProcess>> _open;

    public ScpClient(Func<string, CancellationToken, Task<SshExecProcess>> open) => _open = open;

    public ScpClient(ISshSession session) : this((command, ct) => session.OpenExecAsync(command, ct)) { }

    public static string Quote(string path)
    {
        if (string.IsNullOrEmpty(path) || path.Any(ch => ch == '\0' || ch == '\r' || ch == '\n'))
            throw new ArgumentException("invalid remote path");
        return "'" + path.Replace("'", "'\\''") + "'";
    }

    public async Task UploadFileAsync(string localPath, string remotePath, CancellationToken cancellationToken = default, Action<long>? progress = null)
    {
        var info = new FileInfo(localPath);
        if (!info.Exists) throw new FileNotFoundException("local file not found", localPath);
        var name = Path.GetFileName(remotePath);
        if (string.IsNullOrEmpty(name)) name = Path.GetFileName(localPath);
        if (name is "." or ".." || name.Contains('/') || name.Contains('\\') || name.Any(char.IsControl))
            throw new ArgumentException("invalid remote file name");
        var command = "scp -t -p -- " + Quote(remotePath);
        using var process = await _open(command, cancellationToken);
        await ReadAckAsync(process.StandardOutput, cancellationToken);
        var header = $"C{ModeString(false)} {info.Length} {name}\n";
        await WriteAsync(process.StandardInput, Encoding.UTF8.GetBytes(header), cancellationToken);
        await ReadAckAsync(process.StandardOutput, cancellationToken);
        await using (var source = new FileStream(localPath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true))
        {
            var buffer = new byte[65536];
            long total = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
            {
                await WriteAsync(process.StandardInput, buffer.AsMemory(0, read), cancellationToken);
                total += read;
                progress?.Invoke(total);
            }
        }
        await WriteAsync(process.StandardInput, new byte[] { 0 }, cancellationToken);
        await ReadAckAsync(process.StandardOutput, cancellationToken);
        process.WriteEof();
        var exit = await process.WaitForExitAsync(cancellationToken);
        if (exit != 0)
            throw new IOException($"scp upload failed (exit {exit}): {process.StandardError.Trim()}");
    }

    public async Task DownloadFileAsync(string remotePath, string localPath, CancellationToken cancellationToken = default, Action<long>? progress = null)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(localPath));
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        var command = "scp -f -p -- " + Quote(remotePath);
        using var process = await _open(command, cancellationToken);
        var stdin = process.StandardInput;
        var stdout = process.StandardOutput;
        await WriteAsync(stdin, new byte[] { 0 }, cancellationToken);
        var buffer = new byte[65536];
        var temp = localPath + ".scp-" + Guid.NewGuid().ToString("N")[..8];
        var receivedAny = false;
        try
        {
            while (true)
            {
                var first = await ReadByteAsync(stdout, cancellationToken);
                if (first < 0)
                {
                    if (receivedAny) break;
                    throw new IOException("scp download ended unexpectedly");
                }
                if (first == 0) break; // final end-of-transfer ack
                if (first is 1 or 2)
                {
                    var message = await ReadLineAsync(stdout, cancellationToken);
                    throw new IOException("scp remote error: " + message.Trim());
                }
                if (first == 'T')
                {
                    await ReadLineAsync(stdout, cancellationToken);
                    await WriteAsync(stdin, new byte[] { 0 }, cancellationToken);
                    continue;
                }
                if (first == 'D')
                    throw new IOException("scp sent a directory for a file request");
                if (first != 'C')
                {
                    var rest = await ReadLineAsync(stdout, cancellationToken);
                    throw new IOException("scp protocol error: " + (char)first + rest);
                }
                var header = await ReadLineAsync(stdout, cancellationToken);
                var parts = header.Trim().Split(' ', 3);
                if (parts.Length < 3 || !long.TryParse(parts[1], out var size) || size < 0)
                    throw new IOException("invalid scp control line: " + header);
                var name = parts[2];
                if (name.Length == 0 || name is "." or ".." || name.Contains('/') || name.Contains('\\') || name.Any(char.IsControl))
                    throw new IOException("unsafe scp file name: " + name);
                await WriteAsync(stdin, new byte[] { 0 }, cancellationToken);
                await using (var target = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true))
                {
                    long remaining = size, total = 0;
                    while (remaining > 0)
                    {
                        var toRead = (int)Math.Min(buffer.Length, remaining);
                        var read = await stdout.ReadAsync(buffer.AsMemory(0, toRead), cancellationToken);
                        if (read <= 0) throw new IOException("scp file data ended early");
                        await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                        remaining -= read;
                        total += read;
                        progress?.Invoke(total);
                    }
                }
                await ReadAckAsync(stdout, cancellationToken);
                await WriteAsync(stdin, new byte[] { 0 }, cancellationToken);
                receivedAny = true;
            }
            process.WriteEof();
            var exit = await process.WaitForExitAsync(cancellationToken);
            if (exit != 0) throw new IOException($"scp download failed (exit {exit}): {process.StandardError.Trim()}");
            File.Move(temp, localPath, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { }
            throw;
        }
    }

    private static string ModeString(bool directory) => directory ? "0755" : "0644";

    private static async Task WriteAsync(Stream stream, ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        await stream.WriteAsync(data, cancellationToken);
        await stream.FlushAsync(cancellationToken);
    }

    private static async Task<int> ReadByteAsync(Stream stream, CancellationToken cancellationToken)
    {
        var one = new byte[1];
        var read = await stream.ReadAsync(one.AsMemory(0, 1), cancellationToken);
        return read <= 0 ? -1 : one[0];
    }

    private static async Task<string> ReadLineAsync(Stream stream, CancellationToken cancellationToken)
    {
        var sb = new StringBuilder();
        while (sb.Length < 4096)
        {
            var b = await ReadByteAsync(stream, cancellationToken);
            if (b < 0) break;
            if (b == '\n') break;
            if (b != '\r') sb.Append((char)b);
        }
        return sb.ToString();
    }

    private static async Task ReadAckAsync(Stream stream, CancellationToken cancellationToken)
    {
        var b = await ReadByteAsync(stream, cancellationToken);
        if (b == 0) return;
        if (b < 0) throw new IOException("scp connection closed while waiting for ack");
        if (b is 1 or 2)
        {
            var message = await ReadLineAsync(stream, cancellationToken);
            throw new IOException("scp remote error: " + message.Trim());
        }
        throw new IOException($"unexpected scp response byte: {b}");
    }
}
