using Attoy.Core.Hosts;

namespace Attoy.App.Services;

/// <summary>Parses ssh://user@host:port URLs and user@host[:port] shortcuts for quick connect.</summary>
public static class QuickConnectParser
{
    public static bool TryParse(string? input, out Host host)
    {
        host = new Host();
        var text = input?.Trim() ?? string.Empty;
        if (text.Length == 0) return false;

        var protocol = HostProtocol.Ssh;
        var prefix = string.Empty;
        foreach (var (scheme, kind) in new[]
                 {
                     ("ssh://", HostProtocol.Ssh), ("telnet://", HostProtocol.Telnet), ("vnc://", HostProtocol.Vnc),
                     ("rdp://", HostProtocol.Rdp), ("spice://", HostProtocol.Spice), ("mosh://", HostProtocol.Mosh),
                 })
        {
            if (text.StartsWith(scheme, StringComparison.OrdinalIgnoreCase))
            {
                protocol = kind;
                prefix = scheme;
                break;
            }
        }
        if (prefix.Length > 0 && prefix != "ssh://")
        {
            if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || string.IsNullOrWhiteSpace(uri.Host)) return false;
            var user = Uri.UnescapeDataString(uri.UserInfo);
            if (string.IsNullOrWhiteSpace(user)) user = Environment.UserName;
            var schemePort = uri.Port > 0 ? uri.Port : protocol switch
            {
                HostProtocol.Telnet => 23, HostProtocol.Vnc => 5900, HostProtocol.Rdp => 3389, HostProtocol.Spice => 5930, _ => 22,
            };
            if (schemePort is < 1 or > 65535) return false;
            var schemeAddress = uri.Host.Trim('[', ']');
            host = new Host
            {
                Label = $"{schemeAddress}:{schemePort}", Protocol = protocol, Address = schemeAddress, Port = schemePort, User = user,
            };
            return true;
        }

        if (text.StartsWith("ssh://", StringComparison.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || string.IsNullOrWhiteSpace(uri.Host)) return false;
            var user = Uri.UnescapeDataString(uri.UserInfo);
            if (string.IsNullOrWhiteSpace(user)) user = Environment.UserName;
            var uriPort = uri.Port > 0 ? uri.Port : 22;
            if (uriPort is < 1 or > 65535) return false;
            var address = uri.Host.Trim('[', ']');
            host = new Host
            {
                Label = $"{address}:{uriPort}",
                Protocol = HostProtocol.Ssh,
                Address = address,
                Port = uriPort,
                User = user,
            };
            return true;
        }

        if (text.Any(char.IsWhiteSpace)) return false;
        var at = text.IndexOf('@');
        if (at <= 0 || at == text.Length - 1 || text.IndexOf('@', at + 1) >= 0) return false;
        var username = text[..at];
        var rest = text[(at + 1)..];
        string hostPart;
        var port = 22;
        if (rest.StartsWith('['))
        {
            var close = rest.IndexOf(']');
            if (close <= 1) return false;
            hostPart = rest[1..close];
            var suffix = rest[(close + 1)..];
            if (suffix.Length > 0)
            {
                if (!suffix.StartsWith(':') || !int.TryParse(suffix[1..], out port)) return false;
            }
        }
        else
        {
            var colon = rest.LastIndexOf(':');
            if (colon > 0 && rest.IndexOf(':') == colon)
            {
                hostPart = rest[..colon];
                if (!int.TryParse(rest[(colon + 1)..], out port)) return false;
            }
            else
            {
                hostPart = rest;
            }
        }
        if (string.IsNullOrWhiteSpace(hostPart) || port is < 1 or > 65535) return false;
        if (username.Any(char.IsControl) || hostPart.Any(char.IsControl)) return false;
        host = new Host
        {
            Label = $"{username}@{hostPart}:{port}",
            Protocol = HostProtocol.Ssh,
            Address = hostPart,
            Port = port,
            User = username,
        };
        return true;
    }
}
