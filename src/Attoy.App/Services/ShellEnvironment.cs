using System.Runtime.InteropServices;
using System.Text;

namespace Attoy.App.Services;

/// <summary>Parses KEY=VALUE environment overrides from settings (newline or semicolon separated).</summary>
public static class ShellEnvironment
{
    public static IReadOnlyDictionary<string, string> Parse(string? text)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(text)) return result;
        foreach (var raw in text.Split(['\n', '\r', ';'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var key = line[..eq].Trim();
            if (key.Length == 0 || key.Any(ch => char.IsControl(ch) || ch is '=' or '\0')) continue;
            var value = line[(eq + 1)..].Trim();
            if (value.Length >= 2 && ((value[0] == '"' && value[^1] == '"') || (value[0] == '\'' && value[^1] == '\'')))
                value = value[1..^1];
            result[key] = value;
        }
        return result;
    }
}

/// <summary>Maps Windows paths to WSL paths and adjusts wsl.exe --cd arguments.</summary>
public static class WslPathMapper
{
    public static string ToWslPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return path;
        var trimmed = path.Trim();
        if (trimmed.StartsWith('/')) return trimmed;
        var normalized = trimmed.Replace('\\', '/');
        // \\wsl$\Distro\home\user or \\wsl.localhost\Distro\home\user
        if (normalized.StartsWith("//wsl$/", StringComparison.OrdinalIgnoreCase) ||
            normalized.StartsWith("//wsl.localhost/", StringComparison.OrdinalIgnoreCase))
        {
            var rest = normalized[(normalized.IndexOf('/', 2) + 1)..];
            var slash = rest.IndexOf('/');
            return slash < 0 ? "/" : rest[slash..];
        }
        if (normalized.Length >= 2 && char.IsLetter(normalized[0]) && normalized[1] == ':')
        {
            var drive = char.ToLowerInvariant(normalized[0]);
            var tail = normalized.Length > 2 ? normalized[2..].TrimStart('/') : string.Empty;
            return "/mnt/" + drive + (tail.Length == 0 ? string.Empty : "/" + tail);
        }
        return normalized.StartsWith('/') ? normalized : "/" + normalized;
    }

    public static string ToWindowsPath(string wslPath, string? distro = null)
    {
        var path = (wslPath ?? string.Empty).Trim().Replace('\\', '/');
        if (path.Length == 0) return string.Empty;
        var match = System.Text.RegularExpressions.Regex.Match(path, "^/mnt/([a-zA-Z])(?:/(.*))?$");
        if (match.Success)
        {
            var drive = char.ToUpperInvariant(match.Groups[1].Value[0]);
            var rest = (match.Groups[2].Value ?? string.Empty).Replace('/', '\\');
            return $"{drive}:\\" + rest;
        }
        var name = string.IsNullOrWhiteSpace(distro) ? "Ubuntu" : distro!.Trim();
        return $"\\\\wsl.localhost\\{name}" + path.Replace('/', '\\');
    }

    public static IReadOnlyList<string> ApplyCd(IReadOnlyList<string> args, string wslDirectory)
    {
        var list = args.ToList();
        for (var i = 0; i < list.Count - 1; i++)
        {
            if (list[i] == "--cd")
            {
                list[i + 1] = wslDirectory;
                return list;
            }
        }
        // Insert before the shell separator "--" when present, otherwise after optional -d distro.
        var separator = list.IndexOf("--");
        if (separator >= 0)
        {
            list.InsertRange(separator, ["--cd", wslDirectory]);
            return list;
        }
        list.AddRange(["--cd", wslDirectory]);
        return list;
    }

    public static bool IsWslShell(string shellPath, string? shellId) =>
        (RuntimeInformation.IsOSPlatform(OSPlatform.Windows) &&
         Path.GetFileName(shellPath).Equals("wsl.exe", StringComparison.OrdinalIgnoreCase)) ||
        (!string.IsNullOrEmpty(shellId) && shellId.StartsWith("wsl", StringComparison.OrdinalIgnoreCase));
}
