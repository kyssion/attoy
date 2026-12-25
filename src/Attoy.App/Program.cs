using Avalonia;
using Attoy.App.Services;
using Attoy.Core.Platform;

namespace Attoy.App;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        if (args.Any(arg => arg is "--version" or "--version-probe" or "-V"))
        {
            Console.WriteLine("Attoy " + AppVersion.Value);
            return;
        }
        if (args.Any(arg => arg is "--help" or "-h"))
        {
            Console.WriteLine("""
                Attoy - cross-platform SSH terminal workspace
                Usage: attoy [options] [ssh://user@host:port | user@host | attoy://connect?host=...] [directory | session.xsh]
                  --dir <path>            Open a local terminal in this directory
                  --local-shell <id>      Local shell id (zsh/bash/sh/powershell/gitbash/wsl:<distro>)
                  --command <text>        Run a command in the new local terminal
                  --reuse-window          Reuse the running window for the new launch
                  --new-window            Open a new window even when Attoy is running
                  --start-page <page>     Initial page (hosts/terminal/settings/...)
                  --version               Print version
                """);
            return;
        }
        var dir = DataDirectory.EffectiveDirectory(DataDirectory.Current());
        AppLog.Initialize(dir);
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex)
            {
                AppLog.WriteCrash(ex, "AppDomain.UnhandledException");
            }
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            AppLog.RecordException("task", args.Exception, "UnobservedTaskException");
            args.SetObserved();
        };
        if (Environment.GetEnvironmentVariable("ATTOY_DISABLE_SINGLE_INSTANCE") != "1" &&
            SingleInstance.TrySend(dir, args))
        {
            return; // Primary instance received the args and will focus/reuse or open a window.
        }
        if (Environment.GetEnvironmentVariable("ATTOY_DISABLE_SINGLE_INSTANCE") != "1")
            SingleInstanceRuntime.Start(dir);
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
