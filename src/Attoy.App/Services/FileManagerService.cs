using System.ComponentModel;
using System.Diagnostics;

namespace Attoy.App.Services;

public enum FileManagerPlatform
{
    MacOS,
    Windows,
    Linux,
}

public sealed record FileManagerCommand(string FileName, IReadOnlyList<string> Arguments);

/// <summary>Resolves and launches the native file manager to reveal a local file or open a local directory.</summary>
public static class FileManagerService
{
    public static FileManagerPlatform CurrentPlatform()
    {
        if (OperatingSystem.IsMacOS()) return FileManagerPlatform.MacOS;
        if (OperatingSystem.IsWindows()) return FileManagerPlatform.Windows;
        return FileManagerPlatform.Linux;
    }

    public static FileManagerCommand ResolveRevealCommand(string path, FileManagerPlatform? platform = null)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("路径不能为空。", nameof(path));
        var fullPath = Path.GetFullPath(path.Trim());
        bool isDirectory;
        if (Directory.Exists(fullPath)) isDirectory = true;
        else if (File.Exists(fullPath)) isDirectory = false;
        else throw new FileNotFoundException("路径不存在：" + fullPath, fullPath);
        return (platform ?? CurrentPlatform()) switch
        {
            FileManagerPlatform.MacOS => isDirectory
                ? new FileManagerCommand("/usr/bin/open", [fullPath])
                : new FileManagerCommand("/usr/bin/open", ["-R", fullPath]),
            FileManagerPlatform.Windows => isDirectory
                ? new FileManagerCommand("explorer.exe", [fullPath])
                : new FileManagerCommand("explorer.exe", ["/select," + fullPath]),
            _ => new FileManagerCommand("xdg-open", [isDirectory ? fullPath : Path.GetDirectoryName(fullPath) ?? fullPath]),
        };
    }

    public static Task LaunchRevealAsync(string path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var command = ResolveRevealCommand(path);
        var info = new ProcessStartInfo(command.FileName) { UseShellExecute = false };
        foreach (var argument in command.Arguments) info.ArgumentList.Add(argument);
        try
        {
            using var process = Process.Start(info) ?? throw new InvalidOperationException("无法启动文件管理器：" + command.FileName);
            return Task.CompletedTask;
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException($"无法启动文件管理器「{command.FileName}」：{ex.Message}", ex);
        }
    }
}
