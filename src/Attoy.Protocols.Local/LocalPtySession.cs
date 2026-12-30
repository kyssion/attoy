using System.Runtime.InteropServices;
using Porta.Pty;

namespace Attoy.Protocols.Local;

public sealed record LocalShellOptions
{
    public required string Shell { get; init; }
    public IReadOnlyList<string> Args { get; init; } = [];
    public string? WorkingDirectory { get; init; }
    public IReadOnlyDictionary<string, string>? Environment { get; init; }
    public int Columns { get; init; } = 80;
    public int Rows { get; init; } = 24;
}

public sealed record LocalShellInfo(string Id, string Name, string Path, IReadOnlyList<string> Args, string Glyph = ">_");

/// <summary>One local interactive shell running on a PTY (ConPTY on Windows).</summary>
public sealed class LocalPtySession : IAsyncDisposable
{
    private readonly IPtyConnection _pty;
    private readonly TaskCompletionSource<int> _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private LocalPtySession(IPtyConnection pty)
    {
        _pty = pty;
        _pty.ProcessExited += (_, e) =>
        {
            ExitCode = e.ExitCode;
            Exited = true;
            _exited.TrySetResult(e.ExitCode);
        };
    }

    public Stream ReaderStream => _pty.ReaderStream;
    public Stream WriterStream => _pty.WriterStream;
    public int ProcessId => _pty.Pid;
    public bool Exited { get; private set; }
    public int ExitCode { get; private set; } = int.MinValue;

    public Task<int> WaitForExitAsync(CancellationToken cancellationToken = default) =>
        _exited.Task.WaitAsync(cancellationToken);

    public static async Task<LocalPtySession> StartAsync(LocalShellOptions options, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(options.Shell)) throw new ArgumentException("shell is required", nameof(options));
        var env = new Dictionary<string, string>(StringComparer.Ordinal);
        if (options.Environment is not null)
        {
            foreach (var (key, value) in options.Environment) env[key] = value;
        }
        var ptyOptions = new PtyOptions
        {
            Name = "attoy",
            Cols = Math.Max(1, options.Columns),
            Rows = Math.Max(1, options.Rows),
            Cwd = string.IsNullOrEmpty(options.WorkingDirectory) ? Environment.CurrentDirectory : options.WorkingDirectory,
            App = options.Shell,
            CommandLine = options.Args.ToArray(),
            Environment = env,
        };
        var pty = await PtyProvider.SpawnAsync(ptyOptions, cancellationToken);
        return new LocalPtySession(pty);
    }

    public async ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
    {
        await WriterStream.WriteAsync(data, cancellationToken);
        await WriterStream.FlushAsync(cancellationToken);
    }

    public ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
        ReaderStream.ReadAsync(buffer, cancellationToken);

    public void Resize(int columns, int rows)
    {
        if (columns < 1) columns = 1;
        if (rows < 1) rows = 1;
        _pty.Resize(columns, rows);
    }

    public void Kill()
    {
        try { _pty.Kill(); } catch (Exception) { }
    }

    public ValueTask DisposeAsync()
    {
        try { _pty.Dispose(); } catch (Exception) { }
        return ValueTask.CompletedTask;
    }
}

/// <summary>Finds common shells installed on the machine.</summary>
public static class LocalShellDetector
{
    public static IReadOnlyList<LocalShellInfo> Detect()
    {
        var result = new List<LocalShellInfo>();
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            Add(result, "powershell", "PowerShell", "pwsh.exe", "⚡");
            Add(result, "powershell5", "Windows PowerShell", "powershell.exe", "⚡");
            Add(result, "cmd", "CMD", "cmd.exe", "🪟");
            var gitBash = new[]
            {
                @"C:\Program Files\Git\bin\bash.exe",
                @"C:\Program Files (x86)\Git\bin\bash.exe",
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Git", "bin", "bash.exe"),
            }.FirstOrDefault(File.Exists);
            if (gitBash is not null) result.Add(new LocalShellInfo("gitbash", "Git Bash", gitBash, ["--login", "-i"], "🌿"));
            var wslExe = FindOnPath("wsl.exe");
            if (wslExe is not null)
            {
                foreach (var distro in DetectWslDistros())
                    result.Add(new LocalShellInfo("wsl:" + distro, "WSL · " + distro, wslExe, ["-d", distro, "--cd", "~", "--", "/bin/sh", "-l"], "🐧"));
                if (!result.Any(shell => shell.Id.StartsWith("wsl:", StringComparison.Ordinal)))
                    result.Add(new LocalShellInfo("wsl", "WSL", wslExe, ["--cd", "~", "--", "/bin/sh", "-l"], "🐧"));
            }
            return result;
        }
        var envShell = Environment.GetEnvironmentVariable("SHELL");
        var candidates = new List<(string Id, string Name, string Path)>();
        if (!string.IsNullOrEmpty(envShell)) candidates.Add(("default", "默认 Shell", envShell));
        candidates.Add(("zsh", "Zsh", "/bin/zsh"));
        candidates.Add(("bash", "Bash", "/bin/bash"));
        candidates.Add(("sh", "sh", "/bin/sh"));
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (id, name, path) in candidates)
        {
            if (!File.Exists(path)) continue;
            var resolved = Resolve(path);
            if (!seen.Add(resolved)) continue;
            result.Add(new LocalShellInfo(id, name, path, id == "default" ? ["-l"] : ["-l"], "🐚"));
        }
        return result;
    }

    private static void Add(List<LocalShellInfo> result, string id, string name, string exe, string glyph)
    {
        var path = FindOnPath(exe);
        if (path is not null) result.Add(new LocalShellInfo(id, name, path, [], glyph));
    }

    private static string? FindOnPath(string exe)
    {
        var pathVar = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(dir, exe);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    private static IReadOnlyList<string> DetectWslDistros()
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo("wsl.exe")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("-l");
            psi.ArgumentList.Add("-q");
            using var process = System.Diagnostics.Process.Start(psi);
            if (process is null) return [];
            var output = process.StandardOutput.ReadToEnd();
            if (!process.WaitForExit(3000)) { try { process.Kill(true); } catch (Exception) { } return []; }
            if (process.ExitCode != 0) return [];
            return output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(name => name.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .ToList();
        }
        catch (Exception) { return []; }
    }

    private static string Resolve(string path)
    {
        try
        {
            var target = File.ResolveLinkTarget(path, returnFinalTarget: true);
            return target?.FullName ?? path;
        }
        catch (IOException) { return path; }
    }
}
