using System.Security.Cryptography;
using System.Text.Json;
using Attoy.Core.Json;
using Attoy.Core.I18n;
using Attoy.Core.Records;

namespace Attoy.Core.Workspaces;

public enum WorkspaceLayout
{
    Grid,
    SingleColumn,
    MainRight,
    MainBottom,
    Tabs,
}

public sealed record WorkspaceTerminal
{
    /// <summary>Saved SSH host id; null means a local terminal.</summary>
    public string? HostId { get; init; }
    public string? LocalShell { get; init; }
    public string? Title { get; init; }
    /// <summary>Optional workspace command typed after login (single line, max 1000 chars).</summary>
    public string? Command { get; init; }
    public bool IsLocal => string.IsNullOrWhiteSpace(HostId);
}

public sealed record WorkspaceTemplate
{
    public const int CurrentModelVersion = 1;
    public const int MaxTerminals = 12;
    public int Version { get; init; } = CurrentModelVersion;
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public WorkspaceLayout Layout { get; init; } = WorkspaceLayout.Grid;
    public int Columns { get; init; } = 2;
    public IReadOnlyList<WorkspaceTerminal> Terminals { get; init; } = [];
    /// <summary>User-visible template order; lower values sort first (ties fall back to name).</summary>
    public int SortOrder { get; init; }
}

public static class WorkspaceValidator
{
    public const int MaxCommandLength = 1000;

    public static IReadOnlyList<string> Validate(WorkspaceTemplate template, IReadOnlyDictionary<string, string>? knownHosts = null)
    {
        var errors = new List<string>();
        if (template.Version != WorkspaceTemplate.CurrentModelVersion) errors.Add(Localization.TCurrent("i18n.core.workspace.unsupported_version"));
        if (string.IsNullOrWhiteSpace(template.Name)) errors.Add(Localization.TCurrent("i18n.core.common.name_required"));
        else if (template.Name.Length > 256 || template.Name.Any(char.IsControl)) errors.Add(Localization.TCurrent("i18n.core.common.name_invalid"));
        if (template.Columns is < 1 or > 4) errors.Add(Localization.TCurrent("i18n.core.workspace.columns_range"));
        if (template.Terminals.Count is < 1 or > WorkspaceTemplate.MaxTerminals)
            errors.Add(Localization.FormatCurrent("i18n.core.workspace.terminals_range", WorkspaceTemplate.MaxTerminals));
        for (var i = 0; i < template.Terminals.Count; i++)
        {
            var terminal = template.Terminals[i];
            var label = Localization.FormatCurrent("i18n.core.workspace.terminal_label", i + 1);
            if (!terminal.IsLocal)
            {
                if (knownHosts is not null && !knownHosts.ContainsKey(terminal.HostId!))
                    errors.Add(Localization.FormatCurrent("i18n.core.workspace.terminal_host_not_found", label, terminal.HostId));
            }
            else if (!string.IsNullOrWhiteSpace(terminal.LocalShell) &&
                     (terminal.LocalShell.Length > 64 || terminal.LocalShell.Any(char.IsControl)))
            {
                errors.Add(Localization.FormatCurrent("i18n.core.workspace.terminal_local_shell_invalid", label));
            }
            if (terminal.Command is not null)
            {
                if (terminal.Command.Length > MaxCommandLength) errors.Add(Localization.FormatCurrent("i18n.core.workspace.terminal_command_too_long", label, MaxCommandLength));
                if (terminal.Command.Contains('\n') || terminal.Command.Contains('\r')) errors.Add(Localization.FormatCurrent("i18n.core.workspace.terminal_command_single_line", label));
            }
            if (terminal.Title is { Length: > 256 }) errors.Add(Localization.FormatCurrent("i18n.core.workspace.terminal_title_too_long", label));
        }
        return errors;
    }

    public static WorkspaceTemplate Normalize(WorkspaceTemplate template) => template with
    {
        Name = (template.Name ?? string.Empty).Trim(),
        Columns = Math.Clamp(template.Columns, 1, 4),
        Terminals = template.Terminals.Select(t => t with
        {
            HostId = string.IsNullOrWhiteSpace(t.HostId) ? null : t.HostId.Trim(),
            LocalShell = string.IsNullOrWhiteSpace(t.LocalShell) ? null : t.LocalShell.Trim(),
            Title = string.IsNullOrWhiteSpace(t.Title) ? null : t.Title.Trim(),
            Command = string.IsNullOrWhiteSpace(t.Command) ? null : t.Command.Trim(),
        }).ToList(),
        SortOrder = Math.Max(0, template.SortOrder),
    };

    public static string NewId() => "workspace_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();
}

public sealed class WorkspaceValidationException : Exception
{
    public WorkspaceValidationException(IReadOnlyList<string> errors) : base("invalid workspace: " + string.Join("; ", errors)) => Errors = errors;
    public IReadOnlyList<string> Errors { get; }
}

public sealed class WorkspaceCatalog
{
    private readonly IRecordStore _store;
    public WorkspaceCatalog(IRecordStore store) => _store = store ?? throw new ArgumentNullException(nameof(store));

    public static byte[] Serialize(WorkspaceTemplate template) => JsonSerializer.SerializeToUtf8Bytes(template, AttoyJson.Options);
    public static WorkspaceTemplate Deserialize(byte[] payload) =>
        JsonSerializer.Deserialize<WorkspaceTemplate>(payload, AttoyJson.Options) ?? throw new ConfigStoreException("workspace template record is empty");

    public IReadOnlyList<WorkspaceTemplate> List()
    {
        var result = new List<WorkspaceTemplate>();
        foreach (var record in _store.Load().Records)
        {
            if (record.Kind != RecordKinds.WorkspaceTemplate || record.Payload is null) continue;
            result.Add(Deserialize(record.Payload));
        }
        result.Sort((a, b) =>
        {
            var order = a.SortOrder.CompareTo(b.SortOrder);
            if (order != 0) return order;
            var name = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            return name != 0 ? name : string.CompareOrdinal(a.Id, b.Id);
        });
        return result;
    }

    public WorkspaceTemplate? Get(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        var record = _store.GetRecord(RecordKinds.WorkspaceTemplate, id);
        return record is { Deleted: false, Payload: not null } ? Deserialize(record.Payload) : null;
    }

    public byte[]? GetRevision(string id)
    {
        var record = _store.GetRecord(RecordKinds.WorkspaceTemplate, id);
        return record is { Deleted: false } ? record.Payload : null;
    }

    public WorkspaceTemplate Add(WorkspaceTemplate template, IReadOnlyDictionary<string, string>? knownHosts = null)
    {
        var normalized = WorkspaceValidator.Normalize(template);
        if (string.IsNullOrEmpty(normalized.Id)) normalized = normalized with { Id = WorkspaceValidator.NewId() };
        if (normalized.SortOrder == 0)
        {
            var existingTemplates = List();
            if (existingTemplates.Count > 0)
                normalized = normalized with { SortOrder = existingTemplates.Max(item => item.SortOrder) + 1 };
        }
        Validate(normalized, knownHosts);
        var existing = _store.GetRecord(RecordKinds.WorkspaceTemplate, normalized.Id);
        if (existing is { Deleted: false }) throw new WorkspaceValidationException([Localization.TCurrent("i18n.core.workspace.id_exists")]);
        var change = new Change { Writer = "workspace-catalog" };
        change.Put.Add(new RecordEntry { Kind = RecordKinds.WorkspaceTemplate, Id = normalized.Id, Payload = Serialize(normalized) });
        change.Expected[new RecordKey(RecordKinds.WorkspaceTemplate, normalized.Id)] = null;
        _store.Commit(change);
        return normalized;
    }

    public WorkspaceTemplate Update(WorkspaceTemplate template, byte[] expected, IReadOnlyDictionary<string, string>? knownHosts = null)
    {
        var normalized = WorkspaceValidator.Normalize(template);
        Validate(normalized, knownHosts);
        if (string.IsNullOrEmpty(normalized.Id)) throw new WorkspaceValidationException([Localization.TCurrent("i18n.core.workspace.id_required")]);
        var change = new Change { Writer = "workspace-catalog" };
        change.Put.Add(new RecordEntry { Kind = RecordKinds.WorkspaceTemplate, Id = normalized.Id, Payload = Serialize(normalized) });
        change.Expected[new RecordKey(RecordKinds.WorkspaceTemplate, normalized.Id)] = expected;
        _store.Commit(change);
        return normalized;
    }

    public void Delete(string id)
    {
        var record = _store.GetRecord(RecordKinds.WorkspaceTemplate, id);
        if (record is not { Deleted: false }) throw new ConfigStoreException($"workspace template not found: {id}");
        var change = new Change { Writer = "workspace-catalog" };
        change.Delete.Add(new RecordKey(RecordKinds.WorkspaceTemplate, id));
        change.Expected[new RecordKey(RecordKinds.WorkspaceTemplate, id)] = record.Payload;
        _store.Commit(change);
    }

    /// <summary>Persists a user-visible template order; unknown ids are ignored, remaining templates follow.</summary>
    public bool Reorder(IReadOnlyList<string> orderedIds)
    {
        ArgumentNullException.ThrowIfNull(orderedIds);
        var all = List();
        if (all.Count == 0) return false;
        var byId = all.ToDictionary(item => item.Id, StringComparer.Ordinal);
        var ordered = new List<WorkspaceTemplate>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in orderedIds)
        {
            if (id is not null && byId.TryGetValue(id, out var template) && seen.Add(id))
                ordered.Add(template);
        }
        foreach (var template in all)
        {
            if (seen.Add(template.Id)) ordered.Add(template);
        }
        var change = new Change { Writer = "workspace-catalog-order" };
        for (var index = 0; index < ordered.Count; index++)
        {
            var template = ordered[index];
            if (template.SortOrder == index) continue;
            var record = _store.GetRecord(RecordKinds.WorkspaceTemplate, template.Id);
            if (record is not { Deleted: false, Payload: not null }) continue;
            change.Put.Add(new RecordEntry
            {
                Kind = RecordKinds.WorkspaceTemplate,
                Id = template.Id,
                Payload = Serialize(template with { SortOrder = index }),
            });
            change.Expected[new RecordKey(RecordKinds.WorkspaceTemplate, template.Id)] = record.Payload;
        }
        if (change.Put.Count == 0) return false;
        _store.Commit(change);
        return true;
    }

    private static void Validate(WorkspaceTemplate template, IReadOnlyDictionary<string, string>? knownHosts)
    {
        var errors = WorkspaceValidator.Validate(template, knownHosts);
        if (errors.Count > 0) throw new WorkspaceValidationException(errors);
    }
}
