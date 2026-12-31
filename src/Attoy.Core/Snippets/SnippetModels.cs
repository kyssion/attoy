using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Attoy.Core.Json;
using Attoy.Core.I18n;
using Attoy.Core.Records;

namespace Attoy.Core.Snippets;

public sealed record Snippet
{
    public const int CurrentModelVersion = 1;
    public int Version { get; init; } = CurrentModelVersion;
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Group { get; init; } = string.Empty;
    public string Command { get; init; } = string.Empty;
    public string? Icon { get; init; }
    public string? Color { get; init; }
    public string? Shortcut { get; init; }
    public bool SendEnter { get; init; } = true;
    public bool Background { get; init; }
    public int SortOrder { get; init; }
}

public static partial class SnippetValidator
{
    public const int MaxNameLength = 256;
    public const int MaxGroupLength = 512;
    public const int MaxCommandLength = 10000;
    public const int MaxShortcutLength = 64;

    public static IReadOnlyList<string> Validate(Snippet snippet)
    {
        var errors = new List<string>();
        if (snippet.Version != Snippet.CurrentModelVersion) errors.Add(Localization.TCurrent("i18n.core.snippets.unsupported_version"));
        if (string.IsNullOrWhiteSpace(snippet.Name)) errors.Add(Localization.TCurrent("i18n.core.common.name_required"));
        else if (snippet.Name.Length > MaxNameLength || snippet.Name.Any(char.IsControl)) errors.Add(Localization.TCurrent("i18n.core.common.name_invalid"));
        if (snippet.Group is { Length: > MaxGroupLength } || (snippet.Group?.Any(char.IsControl) ?? false)) errors.Add(Localization.TCurrent("i18n.core.snippets.group_invalid"));
        if (string.IsNullOrWhiteSpace(snippet.Command)) errors.Add(Localization.TCurrent("i18n.core.snippets.command_required"));
        else if (snippet.Command.Length > MaxCommandLength) errors.Add(Localization.FormatCurrent("i18n.core.snippets.command_too_long", MaxCommandLength));
        if (snippet.Shortcut is { Length: > MaxShortcutLength } || (snippet.Shortcut?.Any(char.IsControl) ?? false)) errors.Add(Localization.TCurrent("i18n.core.snippets.shortcut_invalid"));
        return errors;
    }

    public static Snippet Normalize(Snippet snippet) => snippet with
    {
        Name = (snippet.Name ?? string.Empty).Trim(),
        Group = NormalizeGroup(snippet.Group),
        Command = snippet.Command ?? string.Empty,
        Icon = string.IsNullOrWhiteSpace(snippet.Icon) ? null : snippet.Icon.Trim(),
        Color = string.IsNullOrWhiteSpace(snippet.Color) ? null : snippet.Color.Trim(),
        Shortcut = string.IsNullOrWhiteSpace(snippet.Shortcut) ? null : snippet.Shortcut.Trim(),
    };

    public static string NormalizeGroup(string? group) =>
        string.Join('/', (group ?? string.Empty).Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    public static string NewId() => "snippet_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();
}

public sealed class SnippetValidationException : Exception
{
    public SnippetValidationException(IReadOnlyList<string> errors) : base("invalid snippet: " + string.Join("; ", errors)) => Errors = errors;
    public IReadOnlyList<string> Errors { get; }
}

public sealed class SnippetCatalog
{
    private readonly IRecordStore _store;
    public SnippetCatalog(IRecordStore store) => _store = store ?? throw new ArgumentNullException(nameof(store));

    public static byte[] Serialize(Snippet snippet) => JsonSerializer.SerializeToUtf8Bytes(snippet, AttoyJson.Options);
    public static Snippet Deserialize(byte[] payload) =>
        JsonSerializer.Deserialize<Snippet>(payload, AttoyJson.Options) ?? throw new ConfigStoreException("snippet record is empty");

    public IReadOnlyList<Snippet> List()
    {
        var result = new List<Snippet>();
        foreach (var record in _store.Load().Records)
        {
            if (record.Kind != RecordKinds.Snippet || record.Payload is null) continue;
            result.Add(Deserialize(record.Payload));
        }
        result.Sort((a, b) =>
        {
            var order = a.SortOrder.CompareTo(b.SortOrder);
            if (order != 0) return order;
            var group = string.Compare(a.Group, b.Group, StringComparison.OrdinalIgnoreCase);
            return group != 0 ? group : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        });
        return result;
    }

    public Snippet? Get(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        var record = _store.GetRecord(RecordKinds.Snippet, id);
        return record is { Deleted: false, Payload: not null } ? Deserialize(record.Payload) : null;
    }

    public byte[]? GetRevision(string id)
    {
        var record = _store.GetRecord(RecordKinds.Snippet, id);
        return record is { Deleted: false } ? record.Payload : null;
    }

    public Snippet Add(Snippet snippet)
    {
        var normalized = SnippetValidator.Normalize(snippet);
        if (string.IsNullOrEmpty(normalized.Id)) normalized = normalized with { Id = SnippetValidator.NewId() };
        if (normalized.SortOrder <= 0)
        {
            var max = List().Select(item => item.SortOrder).DefaultIfEmpty(0).Max();
            normalized = normalized with { SortOrder = max + 1 };
        }
        Validate(normalized);
        var existing = _store.GetRecord(RecordKinds.Snippet, normalized.Id);
        if (existing is { Deleted: false }) throw new SnippetValidationException([Localization.TCurrent("i18n.core.snippets.id_exists")]);
        var change = new Change { Writer = "snippet-catalog" };
        change.Put.Add(new RecordEntry { Kind = RecordKinds.Snippet, Id = normalized.Id, Payload = Serialize(normalized) });
        change.Expected[new RecordKey(RecordKinds.Snippet, normalized.Id)] = null;
        _store.Commit(change);
        return normalized;
    }

    public Snippet Update(Snippet snippet, byte[] expected)
    {
        var normalized = SnippetValidator.Normalize(snippet);
        Validate(normalized);
        if (string.IsNullOrEmpty(normalized.Id)) throw new SnippetValidationException([Localization.TCurrent("i18n.core.snippets.id_required")]);
        var change = new Change { Writer = "snippet-catalog" };
        change.Put.Add(new RecordEntry { Kind = RecordKinds.Snippet, Id = normalized.Id, Payload = Serialize(normalized) });
        change.Expected[new RecordKey(RecordKinds.Snippet, normalized.Id)] = expected;
        _store.Commit(change);
        return normalized;
    }

    public void Delete(string id)
    {
        var record = _store.GetRecord(RecordKinds.Snippet, id);
        if (record is not { Deleted: false }) throw new ConfigStoreException($"snippet not found: {id}");
        var change = new Change { Writer = "snippet-catalog" };
        change.Delete.Add(new RecordKey(RecordKinds.Snippet, id));
        change.Expected[new RecordKey(RecordKinds.Snippet, id)] = record.Payload;
        _store.Commit(change);
    }

    public bool Reorder(IReadOnlyList<string> orderedIds)
    {
        var list = List();
        if (list.Count == 0) return false;
        var byId = list.ToDictionary(item => item.Id, StringComparer.Ordinal);
        var ordered = new List<Snippet>();
        foreach (var id in orderedIds)
            if (byId.TryGetValue(id, out var snippet) && !ordered.Contains(snippet)) ordered.Add(snippet);
        foreach (var snippet in list) if (!ordered.Contains(snippet)) ordered.Add(snippet);
        var order = 1;
        foreach (var snippet in ordered)
        {
            var current = Get(snippet.Id);
            if (current is null) continue;
            var changed = current with { SortOrder = order++ };
            var revision = GetRevision(snippet.Id);
            if (revision is null) continue;
            try { Update(changed, revision); } catch (Exception) { }
        }
        return true;
    }

    private static void Validate(Snippet snippet)
    {
        var errors = SnippetValidator.Validate(snippet);
        if (errors.Count > 0) throw new SnippetValidationException(errors);
    }
}

public sealed record SnippetVariable(string Name, string DefaultValue);

/// <summary>Extracts and expands {{name}} / {{name:default}} variables in snippet commands.</summary>
public static partial class SnippetTemplate
{
    [GeneratedRegex(@"\{\{\s*([A-Za-z_][A-Za-z0-9_]*)\s*(?::([^}]*))?\s*\}\}")]
    private static partial Regex VariableRegex();

    public static IReadOnlyList<SnippetVariable> ExtractVariables(string? command)
    {
        if (string.IsNullOrEmpty(command)) return [];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<SnippetVariable>();
        foreach (Match match in VariableRegex().Matches(command))
        {
            var name = match.Groups[1].Value;
            if (!seen.Add(name)) continue;
            result.Add(new SnippetVariable(name, match.Groups[2].Success ? match.Groups[2].Value : string.Empty));
        }
        return result;
    }

    public static string Resolve(string? command, IReadOnlyDictionary<string, string>? values)
    {
        if (string.IsNullOrEmpty(command)) return string.Empty;
        return VariableRegex().Replace(command, match =>
        {
            var name = match.Groups[1].Value;
            if (values is not null && values.TryGetValue(name, out var value) && !string.IsNullOrEmpty(value)) return value;
            return match.Groups[2].Success ? match.Groups[2].Value : string.Empty;
        });
    }
}
