using System.Text;
using System.Text.Json;
using Attoy.Ai;
using Attoy.Core.Hosts;
using Attoy.Core.Records;
using Attoy.Core.Settings;
using Attoy.Remote;

namespace Attoy.App.Services;

internal static class AiToolParsing
{
    public static bool TryCommand(string argumentsJson, int maxLength, out string command, out string error)
    {
        command = string.Empty;
        if (!AiToolArguments.TryParseObject(argumentsJson, out var root, out error)) return false;
        var value = AiToolArguments.GetString(root, "command", maxLength + 1)?.Trim();
        if (string.IsNullOrWhiteSpace(value))
        {
            error = Localization.TCurrent("i18n.ai_tools.missing_command");
            return false;
        }
        if (value.Length > maxLength)
        {
            error = Localization.FormatCurrent("i18n.ai_tools.command_too_long", maxLength);
            return false;
        }
        command = value;
        return true;
    }

    public static bool TryGetInt(JsonElement root, string name, int defaultValue, int min, int max, out int value, out string error)
    {
        value = defaultValue;
        error = string.Empty;
        if (!root.TryGetProperty(name, out var element)) return true;
        if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt32(out value) || value < min || value > max)
        {
            error = Localization.FormatCurrent("i18n.ai_tools.int_range_invalid", name, min, max);
            return false;
        }
        return true;
    }

    public static string Format(string text, int max)
    {
        var single = text.Replace('\n', ' ').Replace('\r', ' ');
        return single.Length <= max ? single : single[..max] + "…";
    }

    public static bool IsSafeRemotePath(string? path, out string normalized)
    {
        normalized = RemotePath.Normalize(path);
        return normalized != "." && normalized != "/" && normalized.Length <= 1024 && !normalized.Any(char.IsControl);
    }

    public static AiToolExecutionResult Fail(string message) => new(false, message);
}

public sealed class TerminalStartTool : AiTool
{
    public override string Name => "terminal_start";
    public override string Description => Localization.TCurrent("i18n.ai_tools.terminal_start_description");
    public override string ParametersJsonSchema =>
        "{\"type\":\"object\",\"properties\":{\"command\":{\"type\":\"string\",\"description\":"
        + AiToolArguments.QuoteJson(Localization.TCurrent("i18n.ai_tools.terminal_start_schema_command"))
        + "}},\"required\":[\"command\"],\"additionalProperties\":false}";
    public override AiRiskLevel BaseRisk => AiRiskLevel.High;

    public override AiRiskLevel AssessRisk(string argumentsJson) =>
        AiToolParsing.TryCommand(argumentsJson, 2000, out var command, out _)
            ? (AiRiskLevel)Math.Max((int)AiRiskLevel.High, (int)AiRiskClassifier.ClassifyCommand(command))
            : AiRiskLevel.High;

    public override string DescribeImpact(string argumentsJson)
    {
        if (!AiToolParsing.TryCommand(argumentsJson, 2000, out var command, out _)) return Description;
        return Localization.FormatCurrent("i18n.ai_tools.terminal_start_impact", AiToolParsing.Format(command, 200));
    }

    public override Task<AiToolExecutionResult> ExecuteAsync(AiToolHost host, string argumentsJson, CancellationToken cancellationToken = default)
    {
        if (!AiToolParsing.TryCommand(argumentsJson, 2000, out var command, out var error))
            return Task.FromResult(AiToolParsing.Fail(error));
        var runner = host.GetRemoteStreamRunner();
        if (runner is null)
            return Task.FromResult(AiToolParsing.Fail(Localization.TCurrent("i18n.ai_tools.no_ssh_session_background")));
        try
        {
            var task = host.BackgroundTasks.Start(runner, command);
            return Task.FromResult(new AiToolExecutionResult(true,
                Localization.FormatCurrent("i18n.ai_tools.terminal_task_started", task.Id, AiToolParsing.Format(command, 120))));
        }
        catch (InvalidOperationException ex)
        {
            return Task.FromResult(AiToolParsing.Fail(ex.Message));
        }
    }
}

public sealed class TerminalPollTool : AiTool
{
    public override string Name => "terminal_poll";
    public override string Description => Localization.TCurrent("i18n.ai_tools.terminal_poll_description");
    public override string ParametersJsonSchema =>
        "{\"type\":\"object\",\"properties\":{\"id\":{\"type\":\"string\",\"description\":"
        + AiToolArguments.QuoteJson(Localization.TCurrent("i18n.ai_tools.terminal_task_id_schema"))
        + "},\"offset\":{\"type\":\"integer\",\"description\":"
        + AiToolArguments.QuoteJson(Localization.TCurrent("i18n.ai_tools.terminal_poll_schema_offset"))
        + "},\"limit\":{\"type\":\"integer\",\"description\":"
        + AiToolArguments.QuoteJson(Localization.TCurrent("i18n.ai_tools.terminal_poll_schema_limit"))
        + "}},\"required\":[\"id\"],\"additionalProperties\":false}";
    public override AiRiskLevel BaseRisk => AiRiskLevel.Low;

    public override Task<AiToolExecutionResult> ExecuteAsync(AiToolHost host, string argumentsJson, CancellationToken cancellationToken = default)
    {
        if (!AiToolArguments.TryParseObject(argumentsJson, out var root, out var error))
            return Task.FromResult(AiToolParsing.Fail(error));
        var id = AiToolArguments.GetString(root, "id", 64)?.Trim();
        if (string.IsNullOrWhiteSpace(id))
            return Task.FromResult(AiToolParsing.Fail(Localization.TCurrent("i18n.ai_tools.missing_id")));
        if (!AiToolParsing.TryGetInt(root, "offset", 0, 0, 1_000_000, out var offset, out error) ||
            !AiToolParsing.TryGetInt(root, "limit", 4000, 1, 8000, out var limit, out error))
            return Task.FromResult(AiToolParsing.Fail(error));
        var poll = host.BackgroundTasks.Poll(id, offset, limit);
        if (poll is null) return Task.FromResult(AiToolParsing.Fail(Localization.FormatCurrent("i18n.ai_tools.terminal_task_not_found", id)));
        var builder = new StringBuilder();
        builder.Append(Localization.FormatCurrent("i18n.ai_tools.terminal_poll_status",
            poll.Id, poll.State, poll.OutputLength, poll.Offset, poll.NextOffset, poll.HasMore, poll.Truncated));
        if (!string.IsNullOrEmpty(poll.Error)) builder.Append(Localization.FormatCurrent("i18n.ai_tools.terminal_poll_error", poll.Error));
        builder.Append(Localization.TCurrent("i18n.ai_tools.terminal_poll_output_header")).Append(poll.Output);
        return Task.FromResult(new AiToolExecutionResult(true, builder.ToString(), poll.Truncated));
    }
}

public sealed class TerminalStopTool : AiTool
{
    public override string Name => "terminal_stop";
    public override string Description => Localization.TCurrent("i18n.ai_tools.terminal_stop_description");
    public override string ParametersJsonSchema =>
        "{\"type\":\"object\",\"properties\":{\"id\":{\"type\":\"string\",\"description\":"
        + AiToolArguments.QuoteJson(Localization.TCurrent("i18n.ai_tools.terminal_task_id_schema"))
        + "}},\"required\":[\"id\"],\"additionalProperties\":false}";
    public override AiRiskLevel BaseRisk => AiRiskLevel.Medium;

    public override string DescribeImpact(string argumentsJson)
    {
        if (!AiToolArguments.TryParseObject(argumentsJson, out var root, out _)) return Description;
        var id = AiToolArguments.GetString(root, "id", 64) ?? string.Empty;
        return Localization.FormatCurrent("i18n.ai_tools.terminal_stop_impact", id);
    }

    public override Task<AiToolExecutionResult> ExecuteAsync(AiToolHost host, string argumentsJson, CancellationToken cancellationToken = default)
    {
        if (!AiToolArguments.TryParseObject(argumentsJson, out var root, out var error))
            return Task.FromResult(AiToolParsing.Fail(error));
        var id = AiToolArguments.GetString(root, "id", 64)?.Trim();
        if (string.IsNullOrWhiteSpace(id))
            return Task.FromResult(AiToolParsing.Fail(Localization.TCurrent("i18n.ai_tools.missing_id")));
        if (!host.BackgroundTasks.TryGet(id, out var task))
            return Task.FromResult(AiToolParsing.Fail(Localization.FormatCurrent("i18n.ai_tools.terminal_task_not_found", id)));
        if (host.BackgroundTasks.Stop(id))
            return Task.FromResult(new AiToolExecutionResult(true, Localization.FormatCurrent("i18n.ai_tools.terminal_task_stopped", id)));
        return Task.FromResult(new AiToolExecutionResult(true, Localization.FormatCurrent("i18n.ai_tools.terminal_task_already_finished", id, task.State)));
    }
}

public sealed class SftpListTool : AiTool
{
    public override string Name => "sftp_list";
    public override string Description => Localization.TCurrent("i18n.ai_tools.sftp_list_description");
    public override string ParametersJsonSchema =>
        "{\"type\":\"object\",\"properties\":{\"path\":{\"type\":\"string\",\"description\":"
        + AiToolArguments.QuoteJson(Localization.TCurrent("i18n.ai_tools.sftp_list_schema_path"))
        + "}},\"additionalProperties\":false}";
    public override AiRiskLevel BaseRisk => AiRiskLevel.Low;

    public override async Task<AiToolExecutionResult> ExecuteAsync(AiToolHost host, string argumentsJson, CancellationToken cancellationToken = default)
    {
        if (!AiToolArguments.TryParseObject(argumentsJson, out var root, out var error))
            return AiToolParsing.Fail(error);
        var path = AiToolArguments.GetString(root, "path", 1024) ?? ".";
        IFileBackend? backend;
        try { backend = await host.GetFileBackendAsync(cancellationToken); }
        catch (Exception ex) when (ex is not OperationCanceledException) { return AiToolParsing.Fail(Localization.FormatCurrent("i18n.ai_tools.file_backend_unavailable", ex.Message)); }
        if (backend is null) return AiToolParsing.Fail(Localization.TCurrent("i18n.ai_tools.no_ssh_file_backend"));
        try
        {
            var directory = backend.Normalize(path);
            var entries = await backend.ListAsync(directory, cancellationToken);
            var list = entries
                .OrderBy(entry => entry.Kind == FileEntryKind.Directory ? 0 : 1)
                .ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                .Take(200)
                .ToList();
            if (list.Count == 0) return new AiToolExecutionResult(true, Localization.FormatCurrent("i18n.ai_tools.sftp_list_empty", directory));
            var builder = new StringBuilder();
            builder.AppendLine(Localization.FormatCurrent("i18n.ai_tools.sftp_list_header", directory, entries.Count));
            foreach (var entry in list)
            {
                var kind = entry.Kind switch
                {
                    FileEntryKind.Directory => "d",
                    FileEntryKind.Link => "l",
                    _ => "-",
                };
                builder.AppendLine($"{kind} {entry.Name} | {RemoteStatsFormat.Bytes((ulong)Math.Max(0, entry.Size))} | {entry.Permissions}");
            }
            return new AiToolExecutionResult(true, builder.ToString().TrimEnd(), entries.Count > list.Count);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or InvalidOperationException)
        {
            return AiToolParsing.Fail(Localization.FormatCurrent("i18n.ai_tools.sftp_list_failed", ex.Message));
        }
    }
}

public sealed class SftpReadTool : AiTool
{
    public override string Name => "sftp_read";
    public override string Description => Localization.TCurrent("i18n.ai_tools.sftp_read_description");
    public override string ParametersJsonSchema =>
        "{\"type\":\"object\",\"properties\":{\"path\":{\"type\":\"string\"},\"maxBytes\":{\"type\":\"integer\",\"description\":"
        + AiToolArguments.QuoteJson(Localization.TCurrent("i18n.ai_tools.sftp_read_schema_max_bytes"))
        + "}},\"required\":[\"path\"],\"additionalProperties\":false}";
    public override AiRiskLevel BaseRisk => AiRiskLevel.Low;

    public override async Task<AiToolExecutionResult> ExecuteAsync(AiToolHost host, string argumentsJson, CancellationToken cancellationToken = default)
    {
        if (!AiToolArguments.TryParseObject(argumentsJson, out var root, out var error))
            return AiToolParsing.Fail(error);
        var rawPath = AiToolArguments.GetString(root, "path", 1024);
        if (!AiToolParsing.IsSafeRemotePath(rawPath, out var normalized))
            return AiToolParsing.Fail(Localization.TCurrent("i18n.ai_tools.invalid_remote_path"));
        if (!AiToolParsing.TryGetInt(root, "maxBytes", 8000, 1, 12000, out var maxBytes, out error))
            return AiToolParsing.Fail(error);
        IFileBackend? backend;
        try { backend = await host.GetFileBackendAsync(cancellationToken); }
        catch (Exception ex) when (ex is not OperationCanceledException) { return AiToolParsing.Fail(Localization.FormatCurrent("i18n.ai_tools.file_backend_unavailable", ex.Message)); }
        if (backend is null) return AiToolParsing.Fail(Localization.TCurrent("i18n.ai_tools.no_ssh_file_backend"));
        var temp = Path.Combine(Path.GetTempPath(), "attoy-ai-sftp-read-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            normalized = backend.Normalize(normalized);
            var parent = backend.Parent(normalized);
            var name = RemotePath.FileName(normalized);
            var entries = await backend.ListAsync(parent, cancellationToken);
            var entry = entries.FirstOrDefault(item =>
                string.Equals(item.Name, name, StringComparison.Ordinal) ||
                string.Equals(backend.Normalize(item.FullPath), normalized, StringComparison.Ordinal));
            if (entry is null) return AiToolParsing.Fail(Localization.FormatCurrent("i18n.ai_tools.remote_file_not_found", normalized));
            if (entry.Kind == FileEntryKind.Directory) return AiToolParsing.Fail(Localization.FormatCurrent("i18n.ai_tools.sftp_read_directory_rejected", normalized));
            if (entry.Kind == FileEntryKind.Link) return AiToolParsing.Fail(Localization.FormatCurrent("i18n.ai_tools.sftp_read_symlink_rejected", normalized));
            if (entry.Size > maxBytes)
                return AiToolParsing.Fail(Localization.FormatCurrent("i18n.ai_tools.sftp_read_file_too_large", entry.Size, maxBytes));
            await backend.DownloadAsync(normalized, temp, null, cancellationToken);
            var bytes = await File.ReadAllBytesAsync(temp, cancellationToken);
            if (bytes.Length > maxBytes)
                return AiToolParsing.Fail(Localization.FormatCurrent("i18n.ai_tools.sftp_read_download_too_large", bytes.Length, maxBytes));
            if (Array.IndexOf(bytes, (byte)0) >= 0)
                return new AiToolExecutionResult(true, Localization.FormatCurrent("i18n.ai_tools.sftp_read_binary", bytes.Length, normalized));
            var text = Encoding.UTF8.GetString(bytes);
            return new AiToolExecutionResult(true, Localization.FormatCurrent("i18n.ai_tools.sftp_read_content_header", normalized, bytes.Length, text));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or InvalidOperationException)
        {
            return AiToolParsing.Fail(Localization.FormatCurrent("i18n.ai_tools.sftp_read_failed", ex.Message));
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch (Exception) { }
        }
    }
}

public sealed class SftpWriteTool : AiTool
{
    public override string Name => "sftp_write";
    public override string Description => Localization.TCurrent("i18n.ai_tools.sftp_write_description");
    public override string ParametersJsonSchema => "{\"type\":\"object\",\"properties\":{\"path\":{\"type\":\"string\"},\"content\":{\"type\":\"string\"}},\"required\":[\"path\",\"content\"],\"additionalProperties\":false}";
    public override AiRiskLevel BaseRisk => AiRiskLevel.Medium;

    public override string DescribeImpact(string argumentsJson)
    {
        if (!AiToolArguments.TryParseObject(argumentsJson, out var root, out _)) return Description;
        var path = AiToolArguments.GetString(root, "path", 1024) ?? string.Empty;
        var content = AiToolArguments.GetString(root, "content", 12001) ?? string.Empty;
        return Localization.FormatCurrent("i18n.ai_tools.sftp_write_impact", path, Encoding.UTF8.GetByteCount(content));
    }

    public override async Task<AiToolExecutionResult> ExecuteAsync(AiToolHost host, string argumentsJson, CancellationToken cancellationToken = default)
    {
        if (!AiToolArguments.TryParseObject(argumentsJson, out var root, out var error))
            return AiToolParsing.Fail(error);
        if (!AiToolParsing.IsSafeRemotePath(AiToolArguments.GetString(root, "path", 1024), out var normalized))
            return AiToolParsing.Fail(Localization.TCurrent("i18n.ai_tools.invalid_remote_path"));
        var content = AiToolArguments.GetString(root, "content", 12001);
        if (content is null) return AiToolParsing.Fail(Localization.TCurrent("i18n.ai_tools.missing_content"));
        if (content.Length > 12000) return AiToolParsing.Fail(Localization.TCurrent("i18n.ai_tools.content_too_long"));
        IFileBackend? backend;
        try { backend = await host.GetFileBackendAsync(cancellationToken); }
        catch (Exception ex) when (ex is not OperationCanceledException) { return AiToolParsing.Fail(Localization.FormatCurrent("i18n.ai_tools.file_backend_unavailable", ex.Message)); }
        if (backend is null) return AiToolParsing.Fail(Localization.TCurrent("i18n.ai_tools.no_ssh_file_backend"));
        var temp = Path.Combine(Path.GetTempPath(), "attoy-ai-sftp-write-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            normalized = backend.Normalize(normalized);
            await File.WriteAllTextAsync(temp, content, new UTF8Encoding(false), cancellationToken);
            await backend.UploadAsync(temp, normalized, null, cancellationToken);
            return new AiToolExecutionResult(true, Localization.FormatCurrent("i18n.ai_tools.sftp_write_done", normalized, Encoding.UTF8.GetByteCount(content)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or InvalidOperationException)
        {
            return AiToolParsing.Fail(Localization.FormatCurrent("i18n.ai_tools.sftp_write_failed", ex.Message));
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch (Exception) { }
        }
    }
}

public sealed class SftpDeleteTool : AiTool
{
    public override string Name => "sftp_delete";
    public override string Description => Localization.TCurrent("i18n.ai_tools.sftp_delete_description");
    public override string ParametersJsonSchema => "{\"type\":\"object\",\"properties\":{\"path\":{\"type\":\"string\"}},\"required\":[\"path\"],\"additionalProperties\":false}";
    public override AiRiskLevel BaseRisk => AiRiskLevel.High;

    public override string DescribeImpact(string argumentsJson)
    {
        if (!AiToolArguments.TryParseObject(argumentsJson, out var root, out _)) return Description;
        var path = AiToolArguments.GetString(root, "path", 1024) ?? string.Empty;
        return Localization.FormatCurrent("i18n.ai_tools.sftp_delete_impact", path);
    }

    public override async Task<AiToolExecutionResult> ExecuteAsync(AiToolHost host, string argumentsJson, CancellationToken cancellationToken = default)
    {
        if (!AiToolArguments.TryParseObject(argumentsJson, out var root, out var error))
            return AiToolParsing.Fail(error);
        if (!AiToolParsing.IsSafeRemotePath(AiToolArguments.GetString(root, "path", 1024), out var normalized))
            return AiToolParsing.Fail(Localization.TCurrent("i18n.ai_tools.sftp_delete_root_rejected"));
        IFileBackend? backend;
        try { backend = await host.GetFileBackendAsync(cancellationToken); }
        catch (Exception ex) when (ex is not OperationCanceledException) { return AiToolParsing.Fail(Localization.FormatCurrent("i18n.ai_tools.file_backend_unavailable", ex.Message)); }
        if (backend is null) return AiToolParsing.Fail(Localization.TCurrent("i18n.ai_tools.no_ssh_file_backend"));
        try
        {
            normalized = backend.Normalize(normalized);
            var parent = backend.Parent(normalized);
            var name = RemotePath.FileName(normalized);
            var entries = await backend.ListAsync(parent, cancellationToken);
            var entry = entries.FirstOrDefault(item =>
                string.Equals(item.Name, name, StringComparison.Ordinal) ||
                string.Equals(backend.Normalize(item.FullPath), normalized, StringComparison.Ordinal));
            if (entry is null) return AiToolParsing.Fail(Localization.FormatCurrent("i18n.ai_tools.remote_entry_not_found", normalized));
            await backend.DeleteAsync(entry, cancellationToken);
            return new AiToolExecutionResult(true, Localization.FormatCurrent("i18n.ai_tools.sftp_delete_done", normalized, entry.Kind));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or InvalidOperationException)
        {
            return AiToolParsing.Fail(Localization.FormatCurrent("i18n.ai_tools.sftp_delete_failed", ex.Message));
        }
    }
}

public sealed class HostEditTool : AiTool
{
    public override string Name => "host_edit";
    public override string Description => Localization.TCurrent("i18n.ai_tools.host_edit_description");
    public override string ParametersJsonSchema => "{\"type\":\"object\",\"properties\":{\"hostId\":{\"type\":\"string\"},\"label\":{\"type\":\"string\"},\"group\":{\"type\":\"string\"},\"tags\":{\"type\":\"array\",\"items\":{\"type\":\"string\"}},\"notes\":{\"type\":\"string\"}},\"required\":[\"hostId\"],\"additionalProperties\":false}";
    public override AiRiskLevel BaseRisk => AiRiskLevel.High;

    public override string DescribeImpact(string argumentsJson)
    {
        if (!AiToolArguments.TryParseObject(argumentsJson, out var root, out _)) return Description;
        var hostId = AiToolArguments.GetString(root, "hostId", 128) ?? string.Empty;
        var fields = new List<string>();
        if (root.TryGetProperty("label", out _)) fields.Add("label");
        if (root.TryGetProperty("group", out _)) fields.Add("group");
        if (root.TryGetProperty("tags", out _)) fields.Add("tags");
        if (root.TryGetProperty("notes", out _)) fields.Add("notes");
        var fieldList = fields.Count == 0 ? Localization.TCurrent("i18n.ai_tools.none") : string.Join("/", fields);
        return Localization.FormatCurrent("i18n.ai_tools.host_edit_impact", hostId, fieldList);
    }

    public override Task<AiToolExecutionResult> ExecuteAsync(AiToolHost host, string argumentsJson, CancellationToken cancellationToken = default)
    {
        if (!AiToolArguments.TryParseObject(argumentsJson, out var root, out var error))
            return Task.FromResult(AiToolParsing.Fail(error));
        var hostId = AiToolArguments.GetString(root, "hostId", 128)?.Trim();
        if (string.IsNullOrWhiteSpace(hostId)) return Task.FromResult(AiToolParsing.Fail(Localization.TCurrent("i18n.ai_tools.missing_host_id")));
        var catalog = host.Services.Hosts;
        var current = catalog.Get(hostId);
        if (current is null) return Task.FromResult(AiToolParsing.Fail(Localization.FormatCurrent("i18n.ai_tools.host_not_found", hostId)));
        var revision = catalog.GetRevision(hostId);
        if (revision is null) return Task.FromResult(AiToolParsing.Fail(Localization.FormatCurrent("i18n.ai_tools.host_not_found", hostId)));

        string? label = current.Label;
        if (root.TryGetProperty("label", out var labelElement))
        {
            if (labelElement.ValueKind != JsonValueKind.String) return Task.FromResult(AiToolParsing.Fail(Localization.TCurrent("i18n.ai_tools.host_label_type")));
            label = labelElement.GetString();
        }
        var group = current.Group;
        if (root.TryGetProperty("group", out var groupElement))
        {
            if (groupElement.ValueKind != JsonValueKind.String) return Task.FromResult(AiToolParsing.Fail(Localization.TCurrent("i18n.ai_tools.host_group_type")));
            group = groupElement.GetString() ?? string.Empty;
        }
        var notes = current.Notes;
        if (root.TryGetProperty("notes", out var notesElement))
        {
            if (notesElement.ValueKind != JsonValueKind.String) return Task.FromResult(AiToolParsing.Fail(Localization.TCurrent("i18n.ai_tools.host_notes_type")));
            notes = notesElement.GetString() ?? string.Empty;
        }
        var tags = current.Tags;
        if (root.TryGetProperty("tags", out var tagsElement))
        {
            if (tagsElement.ValueKind != JsonValueKind.Array) return Task.FromResult(AiToolParsing.Fail(Localization.TCurrent("i18n.ai_tools.host_tags_type")));
            var parsed = new List<string>();
            foreach (var item in tagsElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String) return Task.FromResult(AiToolParsing.Fail(Localization.TCurrent("i18n.ai_tools.host_tags_type")));
                var tag = item.GetString()?.Trim() ?? string.Empty;
                if (tag.Length > 64 || tag.Any(char.IsControl)) return Task.FromResult(AiToolParsing.Fail(Localization.TCurrent("i18n.ai_tools.host_tag_invalid")));
                if (tag.Length > 0 && !parsed.Contains(tag, StringComparer.Ordinal)) parsed.Add(tag);
                if (parsed.Count > 32) return Task.FromResult(AiToolParsing.Fail(Localization.TCurrent("i18n.ai_tools.host_tags_too_many")));
            }
            tags = parsed;
        }
        try
        {
            var updated = current with { Label = label ?? string.Empty, Group = group, Tags = tags, Notes = notes };
            var saved = catalog.Update(updated, revision);
            return Task.FromResult(new AiToolExecutionResult(true,
                Localization.FormatCurrent("i18n.ai_tools.host_edit_done",
                    saved.Label, saved.Id, saved.Group, saved.Tags.Count, saved.Notes.Length)));
        }
        catch (Exception ex) when (ex is HostValidationException or HostNotFoundException or ConfigConflictException)
        {
            return Task.FromResult(AiToolParsing.Fail(Localization.FormatCurrent("i18n.ai_tools.host_edit_failed", ex.Message)));
        }
    }
}

public sealed class SettingsSetTool : AiTool
{
    public override string Name => "settings_set";
    public override string Description => Localization.TCurrent("i18n.ai_tools.settings_set_description");
    public override string ParametersJsonSchema =>
        "{\"type\":\"object\",\"properties\":{\"key\":{\"type\":\"string\"},\"valueJson\":{\"type\":\"string\",\"description\":"
        + AiToolArguments.QuoteJson(Localization.TCurrent("i18n.ai_tools.settings_set_schema_value"))
        + "}},\"required\":[\"key\",\"valueJson\"],\"additionalProperties\":false}";
    public override AiRiskLevel BaseRisk => AiRiskLevel.Medium;

    public override string DescribeImpact(string argumentsJson)
    {
        if (!AiToolArguments.TryParseObject(argumentsJson, out var root, out _)) return Description;
        var key = AiToolArguments.GetString(root, "key", 128) ?? string.Empty;
        var value = AiToolArguments.GetString(root, "valueJson", 200) ?? string.Empty;
        return Localization.FormatCurrent("i18n.ai_tools.settings_set_impact", key, AiToolParsing.Format(value, 120));
    }

    public override Task<AiToolExecutionResult> ExecuteAsync(AiToolHost host, string argumentsJson, CancellationToken cancellationToken = default)
    {
        if (!AiToolArguments.TryParseObject(argumentsJson, out var root, out var error))
            return Task.FromResult(AiToolParsing.Fail(error));
        var key = AiToolArguments.GetString(root, "key", 256)?.Trim();
        if (string.IsNullOrWhiteSpace(key)) return Task.FromResult(AiToolParsing.Fail(Localization.TCurrent("i18n.ai_tools.missing_key")));
        var valueJson = AiToolArguments.GetString(root, "valueJson", 4001);
        if (valueJson is null) return Task.FromResult(AiToolParsing.Fail(Localization.TCurrent("i18n.ai_tools.missing_value_json")));
        if (valueJson.Length > 4000) return Task.FromResult(AiToolParsing.Fail(Localization.TCurrent("i18n.ai_tools.value_json_too_long")));
        try
        {
            using var doc = JsonDocument.Parse(valueJson);
            host.Services.Settings.SetJson(key, Encoding.UTF8.GetBytes(valueJson));
            var saved = Encoding.UTF8.GetString(host.Services.Settings.GetRaw(key));
            if (saved.Length > 200) saved = saved[..200] + "…";
            return Task.FromResult(new AiToolExecutionResult(true, Localization.FormatCurrent("i18n.ai_tools.settings_set_done", key, saved)));
        }
        catch (JsonException ex)
        {
            return Task.FromResult(AiToolParsing.Fail(Localization.FormatCurrent("i18n.ai_tools.settings_set_invalid_json", ex.Message)));
        }
        catch (Exception ex) when (ex is SettingException or ConfigConflictException or ArgumentException)
        {
            return Task.FromResult(AiToolParsing.Fail(Localization.FormatCurrent("i18n.ai_tools.settings_set_failed", ex.Message)));
        }
    }
}
