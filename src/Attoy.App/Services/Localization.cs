using System.Reflection;
using System.Text.Json;

namespace Attoy.App.Services;

/// <summary>
/// Runtime localization layer. Navigation/category/page titles are resolved by id;
/// general UI strings come from embedded JSON resources (en / zh-CN / zh-TW) with
/// a caller-provided fallback so partially migrated screens keep working.
/// </summary>
public static class Localization
{
    private static readonly IReadOnlyDictionary<string, string> EnglishStrings = Load("en");
    private static readonly IReadOnlyDictionary<string, string> SimplifiedChineseStrings = Load("zh-CN");
    private static readonly IReadOnlyDictionary<string, string> TraditionalChineseStrings = Load("zh-TW");

    public static string Normalize(string? language) => language switch
    {
        "en" => "en",
        "zh-TW" => "zh-TW",
        _ => "zh-CN",
    };

    public static string NavTitle(string? language, string id) => T(language, "nav." + id, id);

    public static string CategoryTitle(string? language, string id, string fallback) =>
        T(language, "category." + id, fallback);

    public static string PageTitle(string? language, string id, string fallback) =>
        T(language, "page." + id, fallback);

    /// <summary>Look up a resource key for new/updated UI; falls back to the source string.</summary>
    public static string T(string? language, string key, string fallback) => Normalize(language) switch
    {
        "en" => EnglishStrings.TryGetValue(key, out var value) ? value : fallback,
        "zh-TW" => TraditionalChineseStrings.TryGetValue(key, out var value) ? value : fallback,
        _ => SimplifiedChineseStrings.TryGetValue(key, out var value) ? value : fallback,
    };

    /// <summary>Thread/UI current language used by dynamic XAML bindings and view-model helpers.</summary>
    public static string CurrentLanguage { get; private set; } = "zh-CN";

    internal static void SetCurrentLanguage(string? language) => CurrentLanguage = Normalize(language);

    public static string TCurrent(string key) => T(CurrentLanguage, key, key);
    public static string TCurrent(string key, string fallback) => T(CurrentLanguage, key, fallback);

    public static string Format(string? language, string key, string fallback, params object[] args)
    {
        var template = T(language, key, fallback);
        try { return string.Format(System.Globalization.CultureInfo.CurrentCulture, template, args); }
        catch (FormatException) { return template; }
    }

    public static string FormatCurrent(string key, params object[] args) => Format(CurrentLanguage, key, key, args);

    /// <summary>All keys available for a language (used by parity tests and tooling).</summary>
    public static IReadOnlyCollection<string> Keys(string? language) => Normalize(language) switch
    {
        "en" => EnglishStrings.Keys.ToList(),
        "zh-TW" => TraditionalChineseStrings.Keys.ToList(),
        _ => SimplifiedChineseStrings.Keys.ToList(),
    };

    private static IReadOnlyDictionary<string, string> Load(string language)
    {
        var assembly = typeof(Localization).Assembly;
        var name = $"Attoy.App.Resources.Localization.{language}.json";
        using var stream = assembly.GetManifestResourceStream(name);
        if (stream is null) return new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            var values = JsonSerializer.Deserialize<Dictionary<string, string>>(stream);
            return values is null
                ? new Dictionary<string, string>(StringComparer.Ordinal)
                : new Dictionary<string, string>(values, StringComparer.Ordinal);
        }
        catch (JsonException)
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }
    }
}
