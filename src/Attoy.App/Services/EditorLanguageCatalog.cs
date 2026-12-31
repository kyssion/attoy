namespace Attoy.App.Services;

public sealed record EditorLanguageOption(string Id, string Label);

/// <summary>File extension/name to syntax language registry shared by the editor language selector.</summary>
public static class EditorLanguageCatalog
{
    public static readonly IReadOnlyList<EditorLanguageOption> All =
    [
        new("plain", Localization.TCurrent("i18n.service.editor.language_plain")), new("csharp", "C#"), new("c", "C/C++"), new("javascript", "JavaScript"),
        new("typescript", "TypeScript"), new("json", "JSON"), new("markup", "XML/HTML"), new("css", "CSS"),
        new("sql", "SQL"), new("shell", "Shell"), new("python", "Python"), new("go", "Go"),
        new("rust", "Rust"), new("java", "Java"), new("kotlin", "Kotlin"), new("swift", "Swift"),
        new("yaml", "YAML"), new("toml", "TOML"), new("markdown", "Markdown"),
    ];

    public static string Detect(string? fileName)
    {
        var name = Path.GetFileName(fileName ?? string.Empty).ToLowerInvariant();
        var ext = Path.GetExtension(name);
        return ext switch
        {
            ".cs" or ".csx" => "csharp",
            ".c" or ".h" or ".cc" or ".cpp" or ".cxx" or ".hpp" or ".hh" => "c",
            ".js" or ".jsx" or ".mjs" or ".cjs" => "javascript",
            ".ts" or ".tsx" or ".mts" or ".cts" => "typescript",
            ".json" or ".jsonc" => "json",
            ".xml" or ".xaml" or ".axaml" or ".svg" or ".html" or ".htm" or ".csproj" or ".props" or ".targets" or ".plist" or ".resx" => "markup",
            ".css" or ".scss" or ".less" => "css",
            ".sql" => "sql",
            ".sh" or ".bash" or ".zsh" or ".fish" => "shell",
            ".py" or ".pyw" => "python",
            ".go" => "go",
            ".rs" => "rust",
            ".java" => "java",
            ".kt" or ".kts" => "kotlin",
            ".swift" => "swift",
            ".yaml" or ".yml" => "yaml",
            ".toml" => "toml",
            ".md" or ".markdown" => "markdown",
            _ => name switch
            {
                "dockerfile" => "shell",
                "makefile" => "shell",
                _ => "plain",
            },
        };
    }

    public static string Label(string id) =>
        All.FirstOrDefault(option => option.Id == id)?.Label ?? Localization.TCurrent("i18n.service.editor.language_plain");
}
