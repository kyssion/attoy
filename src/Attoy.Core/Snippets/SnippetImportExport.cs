using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Attoy.Core.Json;
using Attoy.Core.I18n;

namespace Attoy.Core.Snippets;

public sealed record SnippetImportResult(IReadOnlyList<Snippet> Snippets, int Skipped, IReadOnlyList<string> Messages);

/// <summary>
/// Imports/exports snippets. Supported import formats: Motty snippets JSON
/// (format=motty-snippets, version=1), Netcatty export, bare JSON array with
/// name/command or name/cmd/title/text aliases, Xshell .qblx/.qbl XML-ish text,
/// and plain text (one command per line).
/// </summary>
public static class SnippetImportExport
{
    public static string ExportMottyJson(IEnumerable<Snippet> snippets)
    {
        var array = new JsonArray();
        foreach (var snippet in snippets)
        {
            array.Add(new JsonObject
            {
                ["name"] = snippet.Name,
                ["group"] = snippet.Group,
                ["command"] = snippet.Command,
                ["sendEnter"] = snippet.SendEnter,
                ["shortcut"] = snippet.Shortcut,
                ["icon"] = snippet.Icon,
                ["color"] = snippet.Color,
            });
        }
        var root = new JsonObject
        {
            ["format"] = "motty-snippets",
            ["version"] = 1,
            ["snippets"] = array,
        };
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }

    public static string ExportPlainText(IEnumerable<Snippet> snippets) =>
        string.Join("\n", snippets.Select(s => s.Command.Replace("\r", "").Replace("\n", " "))) + "\n";

    public static SnippetImportResult Parse(string text, string? fileName = null)
    {
        var messages = new List<string>();
        var trimmed = text.Trim();
        if (trimmed.StartsWith('[') || trimmed.StartsWith('{'))
        {
            try { return ParseJson(trimmed, messages); }
            catch (JsonException ex)
            {
                messages.Add(Localization.FormatCurrent("i18n.core.common.json_parse_failed_format", ex.Message));
                return new SnippetImportResult([], 1, messages);
            }
        }
        if (trimmed.StartsWith('<'))
        {
            var xmlResult = ParseXshellXml(trimmed, messages);
            if (xmlResult.Snippets.Count > 0) return xmlResult;
            messages.Add(Localization.TCurrent("i18n.core.snippets.xml_not_recognized"));
        }
        var snippets = new List<Snippet>();
        var skipped = 0;
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var index = 0;
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            index++;
            var name = line.Length <= 40 ? line : line[..40] + "…";
            var snippet = new Snippet { Name = name, Command = line };
            if (ValidateAndAdd(snippet, snippets, messages, fileName, index)) continue;
            skipped++;
        }
        return new SnippetImportResult(snippets, skipped, messages);
    }

    private static SnippetImportResult ParseJson(string text, List<string> messages)
    {
        using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        var root = doc.RootElement;
        JsonElement array;
        if (root.ValueKind == JsonValueKind.Array) array = root;
        else if (root.ValueKind == JsonValueKind.Object)
        {
            if (root.TryGetProperty("format", out var format) && format.ValueKind == JsonValueKind.String &&
                format.GetString()?.Equals("motty-snippets", StringComparison.OrdinalIgnoreCase) == true)
            {
                if (root.TryGetProperty("version", out var version) && version.TryGetInt32(out var v) && v != 1)
                {
                    messages.Add(Localization.FormatCurrent("i18n.core.snippets.unsupported_version_format", v));
                    return new SnippetImportResult([], 1, messages);
                }
            }
            if (!root.TryGetProperty("snippets", out array) && !root.TryGetProperty("commands", out array) &&
                !root.TryGetProperty("bookmarks", out array))
            {
                messages.Add(Localization.TCurrent("i18n.core.snippets.json_missing_array"));
                return new SnippetImportResult([], 1, messages);
            }
        }
        else
        {
            messages.Add(Localization.TCurrent("i18n.core.snippets.json_invalid_root"));
            return new SnippetImportResult([], 1, messages);
        }
        if (array.ValueKind != JsonValueKind.Array)
        {
            messages.Add(Localization.TCurrent("i18n.core.snippets.json_snippets_not_array"));
            return new SnippetImportResult([], 1, messages);
        }
        var snippets = new List<Snippet>();
        var skipped = 0;
        var index = 0;
        foreach (var item in array.EnumerateArray())
        {
            index++;
            if (item.ValueKind != JsonValueKind.Object) { skipped++; continue; }
            var name = Str(item, "name", "title", "label");
            var group = Str(item, "group", "folder", "category");
            var command = Str(item, "command", "cmd", "text", "commandText");
            if (command.Length == 0)
            {
                // Netcatty may store command lines in a "commands" array of objects/strings.
                skipped++;
                continue;
            }
            if (name.Length == 0) name = command.Length <= 40 ? command : command[..40] + "…";
            var sendEnter = true;
            if (item.TryGetProperty("sendEnter", out var se) && se.ValueKind is JsonValueKind.True or JsonValueKind.False)
                sendEnter = se.GetBoolean();
            var snippet = new Snippet
            {
                Name = name,
                Group = group,
                Command = command,
                SendEnter = sendEnter,
                Shortcut = NullIfEmpty(Str(item, "shortcut", "hotkey")),
                Icon = NullIfEmpty(Str(item, "icon")),
                Color = NullIfEmpty(Str(item, "color")),
            };
            if (ValidateAndAdd(snippet, snippets, messages, "json", index)) skipped++;
        }
        return new SnippetImportResult(snippets, skipped, messages);
    }

    private static SnippetImportResult ParseXshellXml(string text, List<string> messages)
    {
        var snippets = new List<Snippet>();
        var skipped = 0;
        // Xshell .qblx contains <item name="..."><command>...</command></item> variants; use tolerant regexes.
        var matches = System.Text.RegularExpressions.Regex.Matches(text,
            @"<item[^>]*?(?:name|title)\s*=\s*""([^""]*)""[^>]*>[\s\S]*?<(?:command|cmd|text)[^>]*>([\s\S]*?)</(?:command|cmd|text)>",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        foreach (System.Text.RegularExpressions.Match match in matches)
        {
            var name = System.Net.WebUtility.HtmlDecode(match.Groups[1].Value).Trim();
            var command = System.Net.WebUtility.HtmlDecode(match.Groups[2].Value).Trim();
            var snippet = new Snippet { Name = name.Length > 0 ? name : command[..Math.Min(40, command.Length)], Command = command };
            if (!ValidateAndAdd(snippet, snippets, messages, "xml", snippets.Count + 1)) skipped++;
        }
        return new SnippetImportResult(snippets, skipped, messages);
    }

    private static bool ValidateAndAdd(Snippet snippet, List<Snippet> target, List<string> messages, string? source, int index)
    {
        var normalized = SnippetValidator.Normalize(snippet);
        if (string.IsNullOrWhiteSpace(normalized.Command))
        {
            messages.Add(Localization.FormatCurrent("i18n.core.snippets.item_empty_command", source ?? Localization.TCurrent("i18n.core.snippets.source_text"), index));
            return false;
        }
        var errors = SnippetValidator.Validate(normalized);
        if (errors.Count > 0)
        {
            messages.Add(Localization.FormatCurrent("i18n.core.snippets.item_errors", source ?? Localization.TCurrent("i18n.core.snippets.source_text"), index, string.Join(Localization.TCurrent("i18n.core.common.list_separator"), errors)));
            return false;
        }
        if (target.Any(existing => existing.Name.Equals(normalized.Name, StringComparison.OrdinalIgnoreCase) &&
                                   existing.Command == normalized.Command))
            return false;
        target.Add(normalized);
        return true;
    }

    private static string Str(JsonElement obj, params string[] names)
    {
        foreach (var name in names)
        {
            if (!obj.TryGetProperty(name, out var value)) continue;
            if (value.ValueKind == JsonValueKind.String) return value.GetString() ?? string.Empty;
            if (value.ValueKind == JsonValueKind.Number) return value.ToString();
        }
        return string.Empty;
    }

    private static string? NullIfEmpty(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
