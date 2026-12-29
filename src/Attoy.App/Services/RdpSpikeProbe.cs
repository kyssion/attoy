using System.Security.Cryptography;
using System.Text;

namespace Attoy.App.Services;

public sealed record RdpSpikeTarget(
    string User, string Host, int Port, string? Shell, int? Width, int? Height, int? WindowWidth, int? WindowHeight, bool ThroughSsh);

public sealed record RdpProbeResult(bool FreeRdpCliFound, string CliPath, bool NativeLibraryConfigured, string LibraryHint, string MatrixSummary);

/// <summary>RDP spike harness: target URL parsing, certificate pin normalization and FreeRDP capability probe.</summary>
public static class RdpSpikeProbe
{
    public static bool TryParseTarget(string? input, out RdpSpikeTarget target, out string error)
    {
        target = default!;
        error = string.Empty;
        var text = (input ?? string.Empty).Trim();
        if (text.Length == 0) { error = "empty RDP URL"; return false; }
        var throughSsh = text.StartsWith("rdp+ssh://", StringComparison.OrdinalIgnoreCase);
        var scheme = throughSsh ? "rdp+ssh://" : "rdp://";
        if (!text.StartsWith(scheme, StringComparison.OrdinalIgnoreCase)) { error = "only rdp:// and rdp+ssh:// are supported"; return false; }
        if (!Uri.TryCreate(throughSsh ? "rdp://" + text[scheme.Length..] : text, UriKind.Absolute, out var uri) || string.IsNullOrWhiteSpace(uri.Host))
        {
            error = "invalid RDP URL";
            return false;
        }
        var user = Uri.UnescapeDataString(uri.UserInfo);
        if (user.Length > 256 || user.Any(char.IsControl)) { error = "invalid RDP user"; return false; }
        if (user.Length == 0 && !throughSsh) { error = "RDP target requires user@host"; return false; }
        var host = uri.Host.Trim('[', ']');
        if (host.Length is 0 or > 255 || host.Any(char.IsControl)) { error = "invalid RDP host"; return false; }
        var port = uri.Port > 0 ? uri.Port : 3389;
        if (port is < 1 or > 65535) { error = "invalid RDP port"; return false; }
        string? shell = null;
        int? width = null, height = null, windowWidth = null, windowHeight = null;
        var query = uri.Query.TrimStart('?');
        if (query.Length > 0)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = pair.IndexOf('=');
                if (eq <= 0) { error = "invalid RDP query parameter"; return false; }
                var key = pair[..eq].ToLowerInvariant();
                if (!seen.Add(key)) { error = "duplicate RDP query parameter"; return false; }
                var value = Uri.UnescapeDataString(pair[(eq + 1)..]);
                switch (key)
                {
                    case "shell":
                        if (value.Length == 0 || value.Length > 32767 || value.Contains('\n') || value.Contains('\r') || value.Any(char.IsControl))
                        { error = "invalid alternate shell"; return false; }
                        shell = value;
                        break;
                    case "resolution":
                        if (!TryParseSize(value, out var rw, out var rh)) { error = "invalid resolution"; return false; }
                        width = rw; height = rh;
                        break;
                    case "width":
                        if (!int.TryParse(value, out var w) || w is < 640 or > 8192) { error = "invalid width"; return false; }
                        width = w;
                        break;
                    case "height":
                        if (!int.TryParse(value, out var h) || h is < 480 or > 8192) { error = "invalid height"; return false; }
                        height = h;
                        break;
                    case "size":
                        if (!TryParseSize(value, out var sw, out var sh)) { error = "invalid size"; return false; }
                        windowWidth = sw; windowHeight = sh;
                        break;
                    default:
                        error = "unknown RDP query parameter: " + key;
                        return false;
                }
            }
            if (width is not null ^ height is not null) { error = "width and height must both be set"; return false; }
            if (resolutionRequested(query) && windowWidth is not null) { error = "resolution and size cannot be combined"; return false; }
            if (windowWidth is > 0 && windowWidth < 720 || windowHeight is > 0 && windowHeight < 465)
            { error = "RDP window size is below minimum 720x465"; return false; }
        }
        target = new RdpSpikeTarget(user, host, port, shell, width, height, windowWidth, windowHeight, throughSsh);
        return true;

        static bool resolutionRequested(string q) =>
            q.Contains("resolution=", StringComparison.OrdinalIgnoreCase) || q.Contains("width=", StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryParseSize(string value, out int width, out int height)
    {
        width = height = 0;
        var parts = value.ToLowerInvariant().Split('x', 2);
        return parts.Length == 2 && int.TryParse(parts[0], out width) && int.TryParse(parts[1], out height) &&
               width is >= 640 and <= 8192 && height is >= 480 and <= 8192;
    }

    public static string NormalizeCertificatePin(string? fingerprint)
    {
        var compact = new string((fingerprint ?? string.Empty).Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant();
        if (compact.Length != 64) throw new ArgumentException("SHA-256 certificate fingerprint must contain 64 hex characters", nameof(fingerprint));
        return string.Join(":", Enumerable.Range(0, 32).Select(i => compact.Substring(i * 2, 2)));
    }

    public static string ComputeSha256Pin(byte[] certificateDer)
    {
        var hash = SHA256.HashData(certificateDer);
        return string.Join(":", hash.Select(b => b.ToString("X2")));
    }

    public static RdpProbeResult ProbeEnvironment(string? pathEnvironment = null)
    {
        var path = (pathEnvironment ?? Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        string? cli = null;
        foreach (var dir in path)
        {
            foreach (var name in new[] { "xfreerdp", "xfreerdp3", "wfreerdp", "sdl-freerdp" })
            {
                var candidate = Path.Combine(dir.Trim(), OperatingSystem.IsWindows() ? name + ".exe" : name);
                if (File.Exists(candidate)) { cli = candidate; break; }
            }
            if (cli is not null) break;
        }
        var configured = Environment.GetEnvironmentVariable("ATTOY_FREERDP_LIBRARY") ?? string.Empty;
        var matrix = "FreeRDP 3.x chosen: TLS+NLA/CredSSP, RDPGFX/AVC444, CLIPRDR/RDPDR/rdpsnd, SSH tunnel via ISshSession; pure-managed alternate rejected for S7; rdesktop GPLv3 incompatible.";
        return new RdpProbeResult(cli is not null, cli ?? string.Empty, !string.IsNullOrWhiteSpace(configured), configured, matrix);
    }
}
