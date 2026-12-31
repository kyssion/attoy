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
    /// <summary>Trusted login terminal: excluded from logs, AI context, recording and session restore.</summary>
    public bool Sensitive { get; init; }
    /// <summary>When set, the local PTY runs this executable directly instead of a user shell.</summary>
    public string? LoginProgram { get; init; }
    public string[]? LoginArgs { get; init; }
    /// <summary>When set, closing the sensitive login terminal triggers an auth status refresh for this CLI adapter.</summary>
    public string? AiCliAdapterId { get; init; }

    public static AppLaunchOptions Parse(IReadOnlyList<string> args)
    {
        string? directory = null, shell = null, command = null, startPage = null, error = null;
        Host? quickConnect = null;
        int? legacyPort = null;
        string? legacyUser = null, legacyIdentity = null;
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
            if (arg.Equals("-ssh", StringComparison.OrdinalIgnoreCase) || arg.Equals("/ssh2", StringComparison.OrdinalIgnoreCase) || arg.Equals("/ssh", StringComparison.OrdinalIgnoreCase))
            {
                var target = NextArg(args, ref i);
                if (string.IsNullOrWhiteSpace(target)) { error ??= Localization.FormatCurrent("i18n.service.launch.missing_target", arg); continue; }
                if (TryParseConnectionTarget(target, out var parsedHost)) quickConnect = parsedHost;
                else error ??= Localization.FormatCurrent("i18n.service.launch.invalid_target", target);
                continue;
            }
            if (arg is "-P" or "--port")
            {
                var portText = NextArg(args, ref i);
                if (int.TryParse(portText, out var parsedPort) && parsedPort is >= 1 and <= 65535) legacyPort = parsedPort;
                else error ??= Localization.FormatCurrent("i18n.service.launch.invalid_port", portText);
                continue;
            }
            if (arg is "-l" or "--login")
            {
                legacyUser = NextArg(args, ref i);
                if (string.IsNullOrWhiteSpace(legacyUser)) error ??= Localization.FormatCurrent("i18n.service.launch.missing_user", arg);
                continue;
            }
            if (arg is "-i" or "--identity")
            {
                legacyIdentity = NextArg(args, ref i);
                if (string.IsNullOrWhiteSpace(legacyIdentity)) error ??= Localization.FormatCurrent("i18n.service.launch.missing_identity", arg);
                continue;
            }
            if (arg is "-url" or "--url")
            {
                var target = NextArg(args, ref i);
                if (string.IsNullOrWhiteSpace(target)) { error ??= Localization.FormatCurrent("i18n.service.launch.missing_url", arg); continue; }
                if (TryParseUrlTarget(target, out var urlHost, out var urlPage, out var urlError))
                {
                    if (urlHost is not null) quickConnect = urlHost;
                    if (!string.IsNullOrWhiteSpace(urlPage)) startPage = urlPage;
                }
                else error ??= urlError ?? Localization.FormatCurrent("i18n.service.launch.invalid_url", target);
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
                    else error ??= deepError ?? Localization.TCurrent("i18n.service.launch.invalid_deeplink");
                }
                else error ??= Localization.TCurrent("i18n.service.launch.invalid_deeplink");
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
                else error ??= fileError ?? Localization.FormatCurrent("i18n.service.launch.invalid_xsh", arg);
                continue;
            }
            if (System.IO.Directory.Exists(arg) && directory is null)
            {
                directory = arg;
                continue;
            }
            error ??= Localization.FormatCurrent("i18n.service.launch.unknown_arg", arg);
        }
        if (quickConnect is not null)
        {
            quickConnect = quickConnect with
            {
                Port = legacyPort ?? quickConnect.Port,
                User = legacyUser ?? quickConnect.User,
                IdentityFile = legacyIdentity ?? quickConnect.IdentityFile,
            };
        }
        else if (legacyPort is not null || legacyUser is not null || legacyIdentity is not null)
        {
            error ??= Localization.TCurrent("i18n.service.launch.legacy_options_require_target");
        }
        if (directory is not null)
        {
            try { directory = Path.GetFullPath(directory); }
            catch (Exception) { error ??= Localization.FormatCurrent("i18n.service.launch.invalid_directory", directory); }
            if (directory is not null && !System.IO.Directory.Exists(directory))
            {
                error ??= Localization.FormatCurrent("i18n.service.launch.directory_missing", directory);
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

    private static bool TryParseConnectionTarget(string target, out Host host)
    {
        if (QuickConnectParser.TryParse(target, out host)) return true;
        var trimmed = target.Trim();
        if (trimmed.Length == 0 || trimmed.Any(char.IsWhiteSpace)) { host = new Host(); return false; }
        var at = trimmed.LastIndexOf('@');
        var user = at >= 0 ? trimmed[..at] : Environment.UserName;
        var hostPart = at >= 0 ? trimmed[(at + 1)..] : trimmed;
        var colon = hostPart.LastIndexOf(':');
        var port = 22;
        var address = hostPart;
        if (colon > 0 && int.TryParse(hostPart[(colon + 1)..], out var parsedPort) && parsedPort is >= 1 and <= 65535)
        {
            address = hostPart[..colon];
            port = parsedPort;
        }
        if (address.Length == 0) { host = new Host(); return false; }
        host = new Host { Label = address, Protocol = HostProtocol.Ssh, Address = address, Port = port, User = user };
        return true;
    }

    private static bool TryParseUrlTarget(string target, out Host? host, out string? page, out string? error)
    {
        host = null;
        page = null;
        error = null;
        if (Uri.TryCreate(target, UriKind.Absolute, out var uri) && uri.Scheme.Equals("attoy", StringComparison.OrdinalIgnoreCase))
            return DeepLink.TryParse(uri, out host, out page, out error);
        if (QuickConnectParser.TryParse(target, out var quick))
        {
            host = quick;
            return true;
        }
        if (TryParseConnectionTarget(target, out var legacy))
        {
            host = legacy;
            return true;
        }
        error = Localization.FormatCurrent("i18n.service.launch.invalid_url", target);
        return false;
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
