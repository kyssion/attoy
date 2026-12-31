using System.Text;
using Attoy.Core.Hosts;

namespace Attoy.App.Services;

/// <summary>Parses attoy:// deep links and Xshell-compatible .xsh session files.</summary>
public static class DeepLink
{
    public static bool TryParse(Uri uri, out Host? host, out string? page, out string? error)
    {
        host = null;
        page = null;
        error = null;
        if (!string.Equals(uri.Scheme, "attoy", StringComparison.OrdinalIgnoreCase))
        {
            error = Localization.TCurrent("i18n.service.deeplink.not_attoy_link");
            return false;
        }
        var action = uri.Host.ToLowerInvariant();
        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(Uri.UnescapeDataString).ToArray();
        var query = ParseQuery(uri.Query);
        string? Query(string key) => query.TryGetValue(key, out var value) ? value : null;

        if (action is "connect" or "ssh" || (action == "page" && segments.Length > 0 && segments[0] == "connect"))
        {
            string? target = null;
            if (action is "connect" or "ssh" && segments.Length > 0)
                target = string.Join("/", segments);
            if (!string.IsNullOrWhiteSpace(Query("host")))
            {
                var address = Query("host")!.Trim();
                var user = string.IsNullOrWhiteSpace(Query("user")) ? Environment.UserName : Query("user")!.Trim();
                var portText = Query("port") ?? "22";
                if (!int.TryParse(portText, out var port) || port is < 1 or > 65535)
                {
                    error = Localization.FormatCurrent("i18n.service.launch.invalid_port", portText);
                    return false;
                }
                host = new Host
                {
                    Label = Query("label") ?? address,
                    Protocol = HostProtocol.Ssh,
                    Address = address,
                    Port = port,
                    User = user,
                    IdentityFile = Query("key"),
                    StartFolder = Query("dir") ?? Query("path"),
                };
                return true;
            }
            if (target is not null && QuickConnectParser.TryParse(target, out var parsed))
            {
                host = parsed with
                {
                    Label = Query("label") ?? parsed.Label,
                    IdentityFile = Query("key"),
                    StartFolder = Query("dir") ?? Query("path"),
                };
                return true;
            }
            error = Localization.TCurrent("i18n.service.deeplink.missing_target");
            return false;
        }
        if (action == "page" && segments.Length > 0)
        {
            page = segments[0].ToLowerInvariant();
            return true;
        }
        if (action is "settings" or "hosts" or "terminal" or "keychain" or "forwards" or "proxies" or "known-hosts" or "workspaces" or "snippets" or "notes")
        {
            page = action;
            return true;
        }
        error = Localization.FormatCurrent("i18n.service.deeplink.unknown_action", action);
        return false;
    }

    public static Host? TryParseXshFile(string path, out string? error)
    {
        error = null;
        try
        {
            var lines = File.ReadAllLines(path, Encoding.UTF8);
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in lines)
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#') || line.StartsWith('[')) continue;
                var eq = line.IndexOf('=');
                if (eq <= 0) continue;
                var key = line[..eq].Trim();
                var value = line[(eq + 1)..].Trim().Trim('"');
                values.TryAdd(key, value);
            }
            var protocol = Get(values, "Protocol", "SessionProtocol") ?? "SSH";
            if (!protocol.Equals("SSH", StringComparison.OrdinalIgnoreCase) &&
                !protocol.Equals("SSH2", StringComparison.OrdinalIgnoreCase))
            {
                error = Localization.FormatCurrent("i18n.service.deeplink.unsupported_xsh_protocol", protocol);
                return null;
            }
            var address = Get(values, "Host", "HostName", "Address");
            if (string.IsNullOrWhiteSpace(address))
            {
                error = Localization.TCurrent("i18n.service.deeplink.xsh_missing_host");
                return null;
            }
            var portText = Get(values, "Port", "PortNumber") ?? "22";
            if (!int.TryParse(portText, out var port) || port is < 1 or > 65535)
            {
                error = Localization.FormatCurrent("i18n.service.deeplink.xsh_invalid_port", portText);
                return null;
            }
            var user = Get(values, "UserName", "User", "LoginUserName") ?? Environment.UserName;
            var label = Get(values, "SessionName", "Name", "Description") ?? Path.GetFileNameWithoutExtension(path);
            return new Host
            {
                Label = label,
                Protocol = HostProtocol.Ssh,
                Address = address.Trim(),
                Port = port,
                User = user.Trim(),
                IdentityFile = Get(values, "UserKey", "IdentityFile", "PrivateKey"),
                StartFolder = Get(values, "StartFolder", "RemoteFolder"),
                LoginCommand = Get(values, "LoginCommand", "Command"),
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            error = Localization.FormatCurrent("i18n.service.deeplink.xsh_read_failed", ex.Message);
            return null;
        }
    }

    private static string? Get(Dictionary<string, string> values, params string[] keys)
    {
        foreach (var key in keys)
            if (values.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)) return value;
        return null;
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            var key = eq < 0 ? pair : pair[..eq];
            var value = eq < 0 ? string.Empty : pair[(eq + 1)..];
            result[Uri.UnescapeDataString(key.Replace("+", " "))] = Uri.UnescapeDataString(value.Replace("+", " "));
        }
        return result;
    }
}
