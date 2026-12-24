using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Attoy.App.Services;

/// <summary>Sends a best-effort native desktop notification without blocking the UI.</summary>
public interface ISystemNotifier
{
    void Notify(string title, string body);
}

public sealed class SystemNotifier : ISystemNotifier
{
    public void Notify(string title, string body)
    {
        if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(body)) return;
        try
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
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
                var psi = new ProcessStartInfo(notifySend) { UseShellExecute = false, CreateNoWindow = true };
                psi.ArgumentList.Add("--app-name");
                psi.ArgumentList.Add("Attoy");
                psi.ArgumentList.Add(title);
                psi.ArgumentList.Add(body);
                StartProcess(psi);
            }
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                var script = """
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
