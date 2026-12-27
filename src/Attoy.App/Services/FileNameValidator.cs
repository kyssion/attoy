namespace Attoy.App.Services;

/// <summary>Validates portable file and directory names across local/remote browsers.</summary>
public static class FileNameValidator
{
    public const int MaxLength = 255;
    private static readonly char[] InvalidChars = ['<', '>', ':', '"', '/', '\\', '|', '?', '*'];
    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    public static string Validate(string? name, string label = "名称")
    {
        var value = name ?? string.Empty;
        if (string.IsNullOrWhiteSpace(value)) throw new ArgumentException(label + "无效：不能为空");
        if (value is "." or "..") throw new ArgumentException(label + "无效：不能为 . 或 ..");
        if (value.Length > MaxLength) throw new ArgumentException($"{label}无效：不能超过 {MaxLength} 个字符");
        if (value.Any(char.IsControl)) throw new ArgumentException(label + "无效：包含控制字符");
        if (value.IndexOfAny(InvalidChars) >= 0)
            throw new ArgumentException(label + "无效：包含非法字符（< > : \" / \\ | ? *）");
        if (value.EndsWith('.') || value.EndsWith(' '))
            throw new ArgumentException(label + "无效：不能以空格或点结尾");
        var stem = value.Split('.')[0];
        if (ReservedNames.Contains(stem))
            throw new ArgumentException($"{label}无效：使用了 Windows 保留名称（{stem}）");
        return value;
    }
}
