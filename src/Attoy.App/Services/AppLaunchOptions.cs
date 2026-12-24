using Attoy.Core.Hosts;

namespace Attoy.App.Services;

/// <summary>Command-line launch options (also used for URL-scheme/quick-connect arguments).</summary>
public sealed record AppLaunchOptions
{
    public string? Directory { get; init; }
    public string? LocalShell { get; init; }
    public string? Command { get; init; }
    public bool ReuseWindow { get; init; }
    public bool NewWindow { get; init; }
    public string? StartPage { get; init; }
    public Host? QuickConnect { get; init; }
    public string? Error { get; init; }

    public static AppLaunchOptions Parse(IReadOnlyList<string> args)
    {
        string? directory = null, shell = null, command = null, startPage = null, error = null;
        Host? quickConnect = null;
        var reuse = false;
        var newWindow = false;
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            if (TryOption(arg, "--dir", out var value))
            {
                directory = value ?? NextArg(args, ref i);
                continue;
            }
            if (TryOption(arg, "--local-shell", out value))
            {
                shell = value ?? NextArg(args, ref i);
                continue;
            }
            if (TryOption(arg, "--command", out value))
            {
                command = value ?? NextArg(args, ref i);
                continue;
            }
            if (TryOption(arg, "--start-page", out value))
            {
                startPage = value ?? NextArg(args, ref i);
                continue;
            }
            if (arg is "--reuse-window")
            {
                reuse = true;
                continue;
            }
            if (arg is "--new-window")
            {
                newWindow = true;
                continue;
            }
            if (arg.StartsWith("--", StringComparison.Ordinal)) continue;
            if (arg.StartsWith("attoy://", StringComparison.OrdinalIgnoreCase))
            {
                if (Uri.TryCreate(arg, UriKind.Absolute, out var uri))
                {
                    var parsed = DeepLink.TryParse(uri, out var deepHost, out var deepPage, out var deepError);
                    if (parsed)
                    {
                        if (deepHost is not null) quickConnect = deepHost;
                        if (!string.IsNullOrWhiteSpace(deepPage)) startPage = deepPage;
                    }
                    else error ??= deepError ?? "无法解析 attoy:// 链接";
                }
                else error ??= "无法解析 attoy:// 链接";
                continue;
            }
            if (QuickConnectParser.TryParse(arg, out var host))
            {
                quickConnect = host;
                continue;
            }
            if (System.IO.File.Exists(arg) && arg.EndsWith(".xsh", StringComparison.OrdinalIgnoreCase))
            {
                var fromFile = DeepLink.TryParseXshFile(arg, out var fileError);
                if (fromFile is not null) quickConnect = fromFile;
                else error ??= fileError ?? "无法解析 .xsh 会话文件：" + arg;
                continue;
            }
            if (System.IO.Directory.Exists(arg) && directory is null)
            {
                directory = arg;
                continue;
            }
            error ??= $"无法识别的启动参数：{arg}";
        }
        if (directory is not null)
        {
            try { directory = Path.GetFullPath(directory); }
            catch (Exception) { error ??= "目录路径无效：" + directory; }
            if (directory is not null && !System.IO.Directory.Exists(directory))
            {
                error ??= "目录不存在：" + directory;
                directory = null;
            }
        }
        return new AppLaunchOptions
        {
            Directory = directory,
            LocalShell = string.IsNullOrWhiteSpace(shell) ? null : shell.Trim(),
            Command = string.IsNullOrWhiteSpace(command) ? null : command.Trim(),
            ReuseWindow = reuse,
            NewWindow = newWindow,
            StartPage = string.IsNullOrWhiteSpace(startPage) ? null : startPage.Trim(),
            QuickConnect = quickConnect,
            Error = error,
        };
    }

    private static bool TryOption(string arg, string name, out string? inlineValue)
    {
        if (arg == name)
        {
            inlineValue = null;
            return true;
        }
        if (arg.StartsWith(name + "=", StringComparison.Ordinal))
        {
            inlineValue = arg[(name.Length + 1)..];
            return true;
        }
        inlineValue = null;
        return false;
    }

    private static string? NextArg(IReadOnlyList<string> args, ref int index)
    {
        if (index + 1 >= args.Count) return null;
        index++;
        return args[index];
    }
}
