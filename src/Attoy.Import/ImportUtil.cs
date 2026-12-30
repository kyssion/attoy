using System.Text;

namespace Attoy.Import;

public static class ImportUtil
{
    static ImportUtil()
    {
        try { Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); } catch (Exception) { }
    }

    /// <summary>Reads text with BOM/UTF-8 strict detection and legacy ANSI (GB18030) fallback for client exports.</summary>
    public static string ReadAllText(string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length >= 2 && ((bytes[0] == 0xFF && bytes[1] == 0xFE) || (bytes[0] == 0xFE && bytes[1] == 0xFF)))
            return Encoding.Unicode.GetString(bytes);
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        try
        {
            return new UTF8Encoding(false, true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            try { return Encoding.GetEncoding("GB18030").GetString(bytes); }
            catch (Exception) { return Encoding.Latin1.GetString(bytes); }
        }
    }

    public static string ExpandHome(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        var value = path.Trim();
        if (value.StartsWith("~/", StringComparison.Ordinal) || value == "~")
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return value == "~" ? home : Path.Combine(home, value[2..]);
        }
        return value;
    }

    public static int ParsePort(string? text, int fallback)
    {
        if (int.TryParse(text?.Trim(), out var port) && port is > 0 and <= 65535) return port;
        return fallback;
    }

    public static bool? ParseBool(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return value.Trim().ToLowerInvariant() switch
        {
            "yes" or "true" or "1" or "on" => true,
            "no" or "false" or "0" or "off" => false,
            _ => null,
        };
    }

    public static string Clean(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var cleaned = new string(value.Where(ch => !char.IsControl(ch) || ch is '\n' or '\t').ToArray()).Trim();
        return cleaned.Length <= maxLength ? cleaned : cleaned[..maxLength];
    }

    public static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    public static IReadOnlyDictionary<string, string> ParseSetEnv(string? value)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(value)) return result;
        foreach (var part in SplitQuoted(value))
        {
            var item = part.Trim();
            if (item.Length == 0) continue;
            var idx = item.IndexOf('=');
            if (idx <= 0) continue;
            var key = item[..idx].Trim();
            var val = item[(idx + 1)..].Trim();
            if (val.Length >= 2 && val[0] == '"' && val[^1] == '"') val = val[1..^1];
            if (key.Length > 0) result[key] = val;
        }
        return result;
    }

    private static IEnumerable<string> SplitQuoted(string text)
    {
        var current = new StringBuilder();
        var quote = false;
        foreach (var ch in text)
        {
            if (ch == '"') { quote = !quote; current.Append(ch); continue; }
            if (ch == ',' && !quote)
            {
                yield return current.ToString();
                current.Clear();
                continue;
            }
            current.Append(ch);
        }
        if (current.Length > 0) yield return current.ToString();
    }

    public static Dictionary<string, string> ParseIniValues(string text, out List<(string Name, Dictionary<string, string> Values)> sections)
    {
        sections = [];
        var currentValues = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string>? target = null;
        foreach (var raw in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith(';')) continue;
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                var name = line[1..^1].Trim();
                target = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                sections.Add((name, target));
                continue;
            }
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var key = line[..eq].Trim();
            var value = line[(eq + 1)..].Trim();
            if (target is not null) target[key] = value;
            currentValues[key] = value;
        }
        return currentValues;
    }

    public static IEnumerable<FileInfo> EnumerateFiles(string path, params string[] extensions)
    {
        if (File.Exists(path)) return [new FileInfo(path)];
        if (!Directory.Exists(path)) return [];
        return Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
            .Where(f => extensions.Length == 0 || extensions.Any(ext => f.EndsWith(ext, StringComparison.OrdinalIgnoreCase)))
            .Select(f => new FileInfo(f))
            .OrderBy(f => f.FullName, StringComparer.Ordinal);
    }
}
