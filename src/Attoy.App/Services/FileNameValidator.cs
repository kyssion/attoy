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

    public static string Validate(string? name, string? label = null)
    {
        var value = name ?? string.Empty;
        label ??= Localization.TCurrent("i18n.service.file_name.default_label");
        if (string.IsNullOrWhiteSpace(value)) throw new ArgumentException(Localization.FormatCurrent("i18n.service.file_name.empty", label));
        if (value is "." or "..") throw new ArgumentException(Localization.FormatCurrent("i18n.service.file_name.dot_or_dotdot", label));
        if (value.Length > MaxLength) throw new ArgumentException(Localization.FormatCurrent("i18n.service.file_name.too_long", label, MaxLength));
        if (value.Any(char.IsControl)) throw new ArgumentException(Localization.FormatCurrent("i18n.service.file_name.control_chars", label));
        if (value.IndexOfAny(InvalidChars) >= 0)
            throw new ArgumentException(Localization.FormatCurrent("i18n.service.file_name.illegal_chars", label));
        if (value.EndsWith('.') || value.EndsWith(' '))
            throw new ArgumentException(Localization.FormatCurrent("i18n.service.file_name.trailing_space_dot", label));
        var stem = value.Split('.')[0];
        if (ReservedNames.Contains(stem))
            throw new ArgumentException(Localization.FormatCurrent("i18n.service.file_name.reserved_name", label, stem));
        return value;
    }
}
