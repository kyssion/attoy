using System.Reflection;
using CoreLocalization = Attoy.Core.I18n.Localization;

namespace Attoy.App.Services;

/// <summary>
/// App-side facade over the shared localization catalog (also used by domain projects).
/// Keeps the existing Attoy.App.Services.Localization API for view models and tests.
/// </summary>
public static class Localization
{
    public static string Normalize(string? language) => CoreLocalization.Normalize(language);
    public static string NavTitle(string? language, string id) => CoreLocalization.NavTitle(language, id);
    public static string CategoryTitle(string? language, string id, string fallback) => CoreLocalization.CategoryTitle(language, id, fallback);
    public static string PageTitle(string? language, string id, string fallback) => CoreLocalization.PageTitle(language, id, fallback);
    public static string T(string? language, string key, string fallback) => CoreLocalization.T(language, key, fallback);
    public static string CurrentLanguage => CoreLocalization.CurrentLanguage;
    public static void SetCurrentLanguage(string? language) => CoreLocalization.SetCurrentLanguage(language);
    public static string TCurrent(string key) => CoreLocalization.TCurrent(key);
    public static string TCurrent(string key, string fallback) => CoreLocalization.TCurrent(key, fallback);
    public static string Format(string? language, string key, string fallback, params object?[] args) => CoreLocalization.Format(language, key, fallback, args);
    public static string FormatCurrent(string key, params object?[] args) => CoreLocalization.FormatCurrent(key, args);
    public static IReadOnlyCollection<string> Keys(string? language) => CoreLocalization.Keys(language);
}
