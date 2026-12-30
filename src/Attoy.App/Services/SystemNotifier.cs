using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Attoy.App.Services;

/// <summary>Sends a best-effort native desktop notification without blocking the UI.</summary>
public interface ISystemNotifier
{
    void Notify(string title, string body);
    /// <summary>Notifies user; platforms that support notification activation should invoke onClick on click.</summary>
    void Notify(string title, string body, Action? onClick) => Notify(title, body);
}

public sealed class SystemNotifier : ISystemNotifier
{
    public void Notify(string title, string body) => Notify(title, body, null);

    public void Notify(string title, string body, Action? onClick)
    {
        if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(body)) return;
        try
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                var terminalNotifier = FindOnPath("terminal-notifier");
                if (terminalNotifier is not null && onClick is not null && !string.IsNullOrWhiteSpace(Environment.ProcessPath))
                {
                    var psi = new ProcessStartInfo(terminalNotifier) { UseShellExecute = false, CreateNoWindow = true };
                    psi.ArgumentList.Add("-title");
                    psi.ArgumentList.Add(title);
                    psi.ArgumentList.Add("-message");
                    psi.ArgumentList.Add(body);
                    psi.ArgumentList.Add("-execute");
                    psi.ArgumentList.Add($"'{Environment.ProcessPath}' --reuse-window attoy://page/terminal");
                    StartProcess(psi);
                    return;
                }
                // Arguments are passed via ArgumentList; AppleScript string literals are escaped.
                Start("/usr/bin/osascript",
                [
                    "-e",
                    $"display notification \"{EscapeAppleScript(body)}\" with title \"{EscapeAppleScript(title)}\"",
                ]);
            }
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            {
                var notifySend = FindOnPath("notify-send");
                if (notifySend is null) return;
                var psi = new ProcessStartInfo(notifySend) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = onClick is not null, RedirectStandardError = true };
                psi.ArgumentList.Add("--app-name");
                psi.ArgumentList.Add("Attoy");
                if (onClick is not null)
                {
                    psi.ArgumentList.Add("--action=default=Focus");
                    psi.ArgumentList.Add("--wait");
                }
                psi.ArgumentList.Add(title);
                psi.ArgumentList.Add(body);
                if (onClick is null)
                {
                    StartProcess(psi);
                    return;
                }
                _ = Task.Run(async () =>
                {
                    try
                    {
                        using var process = Process.Start(psi);
                        if (process is null) return;
                        var action = await process.StandardOutput.ReadToEndAsync();
                        await process.WaitForExitAsync();
                        if (!string.IsNullOrWhiteSpace(action)) onClick();
                    }
                    catch (Exception) { }
                });
            }
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                var focusTarget = Environment.ProcessPath ?? string.Empty;
                var clickable = onClick is not null && !string.IsNullOrWhiteSpace(focusTarget);
                var script = clickable ? """
                    Add-Type -AssemblyName System.Windows.Forms
                    $n = New-Object System.Windows.Forms.NotifyIcon
                    $n.Icon = [System.Drawing.SystemIcons]::Information
                    $n.Visible = $true
                    $n.add_BalloonTipClicked({ Start-Process -FilePath $env:ATTOY_FOCUS_TARGET -ArgumentList '--reuse-window','attoy://page/terminal' })
                    $n.ShowBalloonTip(4000, $env:ATTOY_NOTIFY_TITLE, $env:ATTOY_NOTIFY_BODY, [System.Windows.Forms.ToolTipIcon]::Info)
                    Start-Sleep -Milliseconds 4500
                    $n.Dispose()
                    """ : """
                    Add-Type -AssemblyName System.Windows.Forms
                    $n = New-Object System.Windows.Forms.NotifyIcon
                    $n.Icon = [System.Drawing.SystemIcons]::Information
                    $n.Visible = $true
                    $n.ShowBalloonTip(4000, $env:ATTOY_NOTIFY_TITLE, $env:ATTOY_NOTIFY_BODY, [System.Windows.Forms.ToolTipIcon]::Info)
                    Start-Sleep -Milliseconds 4500
                    $n.Dispose()
                    """;
                var psi = new ProcessStartInfo("powershell.exe")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                psi.ArgumentList.Add("-NoProfile");
                psi.ArgumentList.Add("-NonInteractive");
                psi.ArgumentList.Add("-Command");
                psi.ArgumentList.Add(script);
                psi.Environment["ATTOY_NOTIFY_TITLE"] = title;
                psi.Environment["ATTOY_NOTIFY_BODY"] = body;
                if (clickable) psi.Environment["ATTOY_FOCUS_TARGET"] = focusTarget;
                StartProcess(psi);
            }
        }
        catch (Exception)
        {
            // Notifications are optional; never let a missing platform helper break a session.
        }
    }

    public static string EscapeAppleScript(string text) =>
        (text ?? string.Empty).Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", " ").Replace("\n", " ");

    private static void Start(string file, IReadOnlyList<string> args)
    {
        var psi = new ProcessStartInfo(file) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        StartProcess(psi);
    }

    private static void StartProcess(ProcessStartInfo psi)
    {
        using var process = Process.Start(psi);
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
}
