using System.Text.Json;
using Attoy.Ai;
using Attoy.Core.Json;
using Attoy.Notes;

namespace Attoy.App.Services;

/// <summary>Read-only note listing/query tool shared by the AI assistant, CLI agent and MCP server.</summary>
public sealed class NoteQueryTool : AiTool
{
    public override string Name => "note_query";
    public override string Description => Localization.TCurrent("i18n.ai_tools.note_query_description");
    public override string ParametersJsonSchema =>
        "{\"type\":\"object\",\"properties\":{\"id\":{\"type\":\"string\"},\"query\":{\"type\":\"string\"},\"folderId\":{\"type\":\"string\"},\"tag\":{\"type\":\"string\"},\"limit\":{\"type\":\"integer\",\"minimum\":1,\"maximum\":100},\"includeContent\":{\"type\":\"boolean\"}},\"additionalProperties\":false}";
    public override AiRiskLevel BaseRisk => AiRiskLevel.Low;

    public override Task<AiToolExecutionResult> ExecuteAsync(AiToolHost host, string argumentsJson, CancellationToken cancellationToken = default)
    {
        if (!AiToolArguments.TryParseObject(argumentsJson, out var root, out var error))
            return Task.FromResult(new AiToolExecutionResult(false, error));
        var repository = host.Services.Notes;
        var id = AiToolArguments.GetString(root, "id", 200)?.Trim();
        if (!string.IsNullOrWhiteSpace(id))
        {
            var note = repository.GetNote(id);
            if (note is null)
                return Task.FromResult(new AiToolExecutionResult(false, Localization.FormatCurrent("i18n.ai_tools.note_not_found_format", id)));
            return Task.FromResult(new AiToolExecutionResult(true, JsonSerializer.Serialize(Describe(note, includeContent: true), AttoyJson.Options)));
        }
        var query = AiToolArguments.GetString(root, "query", 500);
        var folderId = AiToolArguments.GetString(root, "folderId", 128);
        var tag = AiToolArguments.GetString(root, "tag", 64);
        var limit = 20;
        if (root.TryGetProperty("limit", out var limitElement) && limitElement.TryGetInt32(out var parsedLimit))
            limit = Math.Clamp(parsedLimit, 1, 100);
        var includeContent = root.TryGetProperty("includeContent", out var includeElement) &&
                             includeElement.ValueKind == JsonValueKind.True;
        var notes = repository.SearchNotes(query, folderId, includeSubfolders: true, tag: tag, limit: limit);
        var result = new
        {
            count = notes.Count,
            notes = notes.Select(note => Describe(note, includeContent)).ToList(),
        };
        return Task.FromResult(new AiToolExecutionResult(true, JsonSerializer.Serialize(result, AttoyJson.Options)));
    }

    private static object Describe(Note note, bool includeContent) => new
    {
        id = note.Id,
        title = note.Title,
        folderId = note.FolderId,
        tags = note.Tags,
        hostIds = note.HostIds,
        hostGroups = note.HostGroups,
        pinned = note.IsPinned,
        sortOrder = note.SortOrder,
        revision = note.Revision,
        revisionId = note.RevisionId,
        parentRevisionId = note.ParentRevisionId,
        createdAt = note.CreatedAt,
        updatedAt = note.UpdatedAt,
        summary = note.Content.Length <= 240 ? note.Content : note.Content[..240] + "…",
        content = includeContent ? note.Content : null,
    };
}

/// <summary>Version-checked note create/update tool. External MCP exposes it only in full-access mode.</summary>
public sealed class NoteEditTool : AiTool
{
    public override string Name => "note_edit";
    public override string Description => Localization.TCurrent("i18n.ai_tools.note_edit_description");
    public override string ParametersJsonSchema =>
        "{\"type\":\"object\",\"properties\":{\"id\":{\"type\":\"string\"},\"expectedRevision\":{\"type\":\"string\"},\"title\":{\"type\":\"string\",\"maxLength\":256},\"content\":{\"type\":\"string\"},\"tags\":{\"type\":\"array\",\"items\":{\"type\":\"string\"}},\"folderId\":{\"type\":\"string\"},\"pinned\":{\"type\":\"boolean\"}},\"additionalProperties\":false}";
    public override AiRiskLevel BaseRisk => AiRiskLevel.Medium;

    public override string DescribeImpact(string argumentsJson)
    {
        if (!AiToolArguments.TryParseObject(argumentsJson, out var root, out _))
            return Description;
        var id = AiToolArguments.GetString(root, "id", 200);
        return string.IsNullOrWhiteSpace(id)
            ? Localization.TCurrent("i18n.ai_tools.note_edit_impact_create")
            : Localization.FormatCurrent("i18n.ai_tools.note_edit_impact_update_format", id);
    }

    public override Task<AiToolExecutionResult> ExecuteAsync(AiToolHost host, string argumentsJson, CancellationToken cancellationToken = default)
    {
        if (!AiToolArguments.TryParseObject(argumentsJson, out var root, out var error))
            return Task.FromResult(new AiToolExecutionResult(false, error));
        var repository = host.Services.Notes;
        var id = AiToolArguments.GetString(root, "id", 200)?.Trim() ?? string.Empty;
        var title = AiToolArguments.GetString(root, "title", Note.MaxTitleLength + 1);
        var content = AiToolArguments.GetString(root, "content", Note.MaxContentLength + 1);
        var folderId = AiToolArguments.GetString(root, "folderId", 128);
        var expectedRevision = AiToolArguments.GetString(root, "expectedRevision", 200)?.Trim();
        var pinned = root.TryGetProperty("pinned", out var pinnedElement) && pinnedElement.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? pinnedElement.GetBoolean() : (bool?)null;
        IReadOnlyList<string>? tags = null;
        if (root.TryGetProperty("tags", out var tagsElement))
        {
            if (tagsElement.ValueKind != JsonValueKind.Array)
                return Task.FromResult(new AiToolExecutionResult(false, Localization.TCurrent("i18n.ai_tools.note_tags_invalid")));
            tags = tagsElement.EnumerateArray()
                .Where(item => item.ValueKind == JsonValueKind.String)
                .Select(item => item.GetString() ?? string.Empty)
                .ToList();
        }
        if (folderId is { Length: > 0 } && repository.GetFolder(folderId) is null)
            return Task.FromResult(new AiToolExecutionResult(false, Localization.TCurrent("i18n.ai_tools.note_folder_not_found")));
        try
        {
            if (id.Length == 0)
            {
                if (title is null && content is null)
                    return Task.FromResult(new AiToolExecutionResult(false, Localization.TCurrent("i18n.ai_tools.note_edit_requires_fields")));
                var created = repository.Save(new Note
                {
                    Title = title ?? string.Empty,
                    Content = content ?? string.Empty,
                    Tags = tags ?? [],
                    FolderId = folderId ?? string.Empty,
                    IsPinned = pinned ?? false,
                });
                return Task.FromResult(new AiToolExecutionResult(true, BuildResult(created, "created", null, null)));
            }
            var existing = repository.GetNote(id);
            if (existing is null)
                return Task.FromResult(new AiToolExecutionResult(false, Localization.FormatCurrent("i18n.ai_tools.note_not_found_format", id)));
            if (string.IsNullOrWhiteSpace(expectedRevision))
                return Task.FromResult(new AiToolExecutionResult(false, Localization.TCurrent("i18n.ai_tools.note_expected_revision_required")));
            if (!MatchesRevision(existing, expectedRevision))
                return Task.FromResult(new AiToolExecutionResult(false,
                    Localization.FormatCurrent("i18n.ai_tools.note_revision_conflict_format", expectedRevision, existing.RevisionId, existing.Revision)));
            var updatedNote = existing with
            {
                Title = title ?? existing.Title,
                Content = content ?? existing.Content,
                Tags = tags ?? existing.Tags,
                FolderId = folderId ?? existing.FolderId,
                IsPinned = pinned ?? existing.IsPinned,
            };
            var saved = repository.SaveChecked(updatedNote, existing.RevisionId);
            NoteFileSyncResult? linkResult = null;
            if (new NoteLocalStateStore(repository.Store).GetLink(saved.Id) is not null)
                linkResult = new NoteFileLinkService(repository).SyncNote(saved.Id);
            var finalNote = linkResult?.Note ?? saved;
            var status = linkResult?.Status == NoteFileLinkService.StatusFileConflict ? NoteFileLinkService.StatusFileConflict : "updated";
            return Task.FromResult(new AiToolExecutionResult(true, BuildResult(finalNote, status, linkResult?.ConflictCopy, linkResult?.Message)));
        }
        catch (NoteRevisionConflictException ex)
        {
            return Task.FromResult(new AiToolExecutionResult(false, ex.Message));
        }
        catch (NoteValidationException ex)
        {
            return Task.FromResult(new AiToolExecutionResult(false, Localization.FormatCurrent("i18n.ai_tools.note_validation_failed_format", string.Join("; ", ex.Errors))));
        }
        catch (Exception ex) when (ex is Attoy.Core.Records.ConfigConflictException or Attoy.Core.Records.ConfigStoreException or JsonException)
        {
            return Task.FromResult(new AiToolExecutionResult(false, Localization.FormatCurrent("i18n.ai_tools.note_save_failed_format", ex.Message)));
        }
    }

    private static bool MatchesRevision(Note note, string expected) =>
        string.Equals(note.RevisionId, expected, StringComparison.Ordinal) ||
        string.Equals(note.Revision.ToString(), expected, StringComparison.Ordinal);

    private static string BuildResult(Note note, string status, Note? conflictCopy, string? message)
    {
        var payload = new
        {
            status,
            message,
            note = new
            {
                id = note.Id,
                title = note.Title,
                content = note.Content,
                folderId = note.FolderId,
                tags = note.Tags,
                hostIds = note.HostIds,
                hostGroups = note.HostGroups,
                pinned = note.IsPinned,
                revision = note.Revision,
                revisionId = note.RevisionId,
                updatedAt = note.UpdatedAt,
            },
            conflictCopy = conflictCopy is null ? null : new
            {
                id = conflictCopy.Id,
                title = conflictCopy.Title,
                revision = conflictCopy.Revision,
                revisionId = conflictCopy.RevisionId,
            },
        };
        return JsonSerializer.Serialize(payload, AttoyJson.Options);
    }
}
