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
            error = "缺少 command 参数。";
            return false;
        }
        if (value.Length > maxLength)
        {
            error = $"command 参数超过 {maxLength} 字符上限。";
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
            error = $"{name} 必须是 {min}..{max} 的整数。";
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
    public override string Description => "在当前 SSH 会话后台启动一条 shell 命令，返回任务 id；使用 terminal_poll 分页读取输出，terminal_stop 停止。";
    public override string ParametersJsonSchema => "{\"type\":\"object\",\"properties\":{\"command\":{\"type\":\"string\",\"description\":\"后台 shell 命令（最多 2000 字符）\"}},\"required\":[\"command\"],\"additionalProperties\":false}";
    public override AiRiskLevel BaseRisk => AiRiskLevel.High;

    public override AiRiskLevel AssessRisk(string argumentsJson) =>
        AiToolParsing.TryCommand(argumentsJson, 2000, out var command, out _)
            ? (AiRiskLevel)Math.Max((int)AiRiskLevel.High, (int)AiRiskClassifier.ClassifyCommand(command))
            : AiRiskLevel.High;

    public override string DescribeImpact(string argumentsJson)
    {
        if (!AiToolParsing.TryCommand(argumentsJson, 2000, out var command, out _)) return Description;
        return "将在当前 SSH 会话后台启动命令：" + AiToolParsing.Format(command, 200);
    }

    public override Task<AiToolExecutionResult> ExecuteAsync(AiToolHost host, string argumentsJson, CancellationToken cancellationToken = default)
    {
        if (!AiToolParsing.TryCommand(argumentsJson, 2000, out var command, out var error))
            return Task.FromResult(AiToolParsing.Fail(error));
        var runner = host.GetRemoteStreamRunner();
        if (runner is null)
            return Task.FromResult(AiToolParsing.Fail("没有已连接的 SSH 会话，无法启动后台命令。"));
        try
        {
            var task = host.BackgroundTasks.Start(runner, command);
            return Task.FromResult(new AiToolExecutionResult(true,
                $"已启动后台任务 {task.Id}（{AiToolParsing.Format(command, 120)}）。使用 terminal_poll 读取输出，terminal_stop 停止。"));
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
    public override string Description => "读取后台任务状态与输出分片（offset/limit 分页，默认 4000 字符，最大 8000）。";
    public override string ParametersJsonSchema => "{\"type\":\"object\",\"properties\":{\"id\":{\"type\":\"string\",\"description\":\"terminal_start 返回的任务 id\"},\"offset\":{\"type\":\"integer\",\"description\":\"输出起始字符偏移，默认 0\"},\"limit\":{\"type\":\"integer\",\"description\":\"本次最多返回字符数，1..8000，默认 4000\"}},\"required\":[\"id\"],\"additionalProperties\":false}";
    public override AiRiskLevel BaseRisk => AiRiskLevel.Low;

    public override Task<AiToolExecutionResult> ExecuteAsync(AiToolHost host, string argumentsJson, CancellationToken cancellationToken = default)
    {
        if (!AiToolArguments.TryParseObject(argumentsJson, out var root, out var error))
            return Task.FromResult(AiToolParsing.Fail(error));
        var id = AiToolArguments.GetString(root, "id", 64)?.Trim();
        if (string.IsNullOrWhiteSpace(id))
            return Task.FromResult(AiToolParsing.Fail("缺少 id 参数。"));
        if (!AiToolParsing.TryGetInt(root, "offset", 0, 0, 1_000_000, out var offset, out error) ||
            !AiToolParsing.TryGetInt(root, "limit", 4000, 1, 8000, out var limit, out error))
            return Task.FromResult(AiToolParsing.Fail(error));
        var poll = host.BackgroundTasks.Poll(id, offset, limit);
        if (poll is null) return Task.FromResult(AiToolParsing.Fail($"后台任务不存在：{id}"));
        var builder = new StringBuilder();
        builder.Append($"任务 {poll.Id} 状态 {poll.State}；输出 {poll.OutputLength} 字符；本次 {poll.Offset}..{poll.NextOffset}；更多 {poll.HasMore}；截断 {poll.Truncated}");
        if (!string.IsNullOrEmpty(poll.Error)) builder.Append("；错误：").Append(poll.Error);
        builder.Append("\n--- 输出 ---\n").Append(poll.Output);
        return Task.FromResult(new AiToolExecutionResult(true, builder.ToString(), poll.Truncated));
    }
}

public sealed class TerminalStopTool : AiTool
{
    public override string Name => "terminal_stop";
    public override string Description => "停止一个仍在运行的后台任务（取消其 SSH exec 通道）。";
    public override string ParametersJsonSchema => "{\"type\":\"object\",\"properties\":{\"id\":{\"type\":\"string\",\"description\":\"terminal_start 返回的任务 id\"}},\"required\":[\"id\"],\"additionalProperties\":false}";
    public override AiRiskLevel BaseRisk => AiRiskLevel.Medium;

    public override string DescribeImpact(string argumentsJson)
    {
        if (!AiToolArguments.TryParseObject(argumentsJson, out var root, out _)) return Description;
        var id = AiToolArguments.GetString(root, "id", 64) ?? string.Empty;
        return $"将停止后台任务 {id}（取消 SSH exec 通道）。";
    }

    public override Task<AiToolExecutionResult> ExecuteAsync(AiToolHost host, string argumentsJson, CancellationToken cancellationToken = default)
    {
        if (!AiToolArguments.TryParseObject(argumentsJson, out var root, out var error))
            return Task.FromResult(AiToolParsing.Fail(error));
        var id = AiToolArguments.GetString(root, "id", 64)?.Trim();
        if (string.IsNullOrWhiteSpace(id))
            return Task.FromResult(AiToolParsing.Fail("缺少 id 参数。"));
        if (!host.BackgroundTasks.TryGet(id, out var task))
            return Task.FromResult(AiToolParsing.Fail($"后台任务不存在：{id}"));
        if (host.BackgroundTasks.Stop(id))
            return Task.FromResult(new AiToolExecutionResult(true, $"已停止后台任务 {id}。"));
        return Task.FromResult(new AiToolExecutionResult(true, $"后台任务 {id} 当前已结束（状态 {task.State}）。"));
    }
}

public sealed class SftpListTool : AiTool
{
    public override string Name => "sftp_list";
    public override string Description => "列出当前 SSH 会话文件后端（SFTP/SCP）中的目录条目。";
    public override string ParametersJsonSchema => "{\"type\":\"object\",\"properties\":{\"path\":{\"type\":\"string\",\"description\":\"远程目录，默认 .\"}},\"additionalProperties\":false}";
    public override AiRiskLevel BaseRisk => AiRiskLevel.Low;

    public override async Task<AiToolExecutionResult> ExecuteAsync(AiToolHost host, string argumentsJson, CancellationToken cancellationToken = default)
    {
        if (!AiToolArguments.TryParseObject(argumentsJson, out var root, out var error))
            return AiToolParsing.Fail(error);
        var path = AiToolArguments.GetString(root, "path", 1024) ?? ".";
        IFileBackend? backend;
        try { backend = await host.GetFileBackendAsync(cancellationToken); }
        catch (Exception ex) when (ex is not OperationCanceledException) { return AiToolParsing.Fail("无法获取文件后端：" + ex.Message); }
        if (backend is null) return AiToolParsing.Fail("没有已连接的 SSH 会话文件后端。");
        try
        {
            var directory = backend.Normalize(path);
            var entries = await backend.ListAsync(directory, cancellationToken);
            var list = entries
                .OrderBy(entry => entry.Kind == FileEntryKind.Directory ? 0 : 1)
                .ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                .Take(200)
                .ToList();
            if (list.Count == 0) return new AiToolExecutionResult(true, $"目录为空：{directory}");
            var builder = new StringBuilder();
            builder.AppendLine($"目录 {directory}（{entries.Count} 项，最多显示 200 项）：");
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
            return AiToolParsing.Fail("列目录失败：" + ex.Message);
        }
    }
}

public sealed class SftpReadTool : AiTool
{
    public override string Name => "sftp_read";
    public override string Description => "读取当前 SSH 会话文件后端中的一个文本文件（默认上限 8000 字节，最大 12000 字节）。";
    public override string ParametersJsonSchema => "{\"type\":\"object\",\"properties\":{\"path\":{\"type\":\"string\"},\"maxBytes\":{\"type\":\"integer\",\"description\":\"最多读取字节数 1..12000，默认 8000\"}},\"required\":[\"path\"],\"additionalProperties\":false}";
    public override AiRiskLevel BaseRisk => AiRiskLevel.Low;

    public override async Task<AiToolExecutionResult> ExecuteAsync(AiToolHost host, string argumentsJson, CancellationToken cancellationToken = default)
    {
        if (!AiToolArguments.TryParseObject(argumentsJson, out var root, out var error))
            return AiToolParsing.Fail(error);
        var rawPath = AiToolArguments.GetString(root, "path", 1024);
        if (!AiToolParsing.IsSafeRemotePath(rawPath, out var normalized))
            return AiToolParsing.Fail("path 必须是有效的远程文件路径。");
        if (!AiToolParsing.TryGetInt(root, "maxBytes", 8000, 1, 12000, out var maxBytes, out error))
            return AiToolParsing.Fail(error);
        IFileBackend? backend;
        try { backend = await host.GetFileBackendAsync(cancellationToken); }
        catch (Exception ex) when (ex is not OperationCanceledException) { return AiToolParsing.Fail("无法获取文件后端：" + ex.Message); }
        if (backend is null) return AiToolParsing.Fail("没有已连接的 SSH 会话文件后端。");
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
            if (entry is null) return AiToolParsing.Fail($"远程文件不存在：{normalized}");
            if (entry.Kind == FileEntryKind.Directory) return AiToolParsing.Fail($"不能把目录当文件读取：{normalized}");
            if (entry.Kind == FileEntryKind.Link) return AiToolParsing.Fail($"拒绝读取符号链接：{normalized}");
            if (entry.Size > maxBytes)
                return AiToolParsing.Fail($"文件大小 {entry.Size} 字节，超过读取上限 {maxBytes} 字节。");
            await backend.DownloadAsync(normalized, temp, null, cancellationToken);
            var bytes = await File.ReadAllBytesAsync(temp, cancellationToken);
            if (bytes.Length > maxBytes)
                return AiToolParsing.Fail($"下载内容 {bytes.Length} 字节，超过读取上限 {maxBytes} 字节。");
            if (Array.IndexOf(bytes, (byte)0) >= 0)
                return new AiToolExecutionResult(true, $"二进制文件（{bytes.Length} 字节，未解码）：{normalized}");
            var text = Encoding.UTF8.GetString(bytes);
            return new AiToolExecutionResult(true, $"[{normalized} · {bytes.Length} 字节]\n{text}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or InvalidOperationException)
        {
            return AiToolParsing.Fail("读取文件失败：" + ex.Message);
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
    public override string Description => "向当前 SSH 会话文件后端写入文本文件（最多 12000 字符；需要审批，覆盖已有文件前请先确认）。";
    public override string ParametersJsonSchema => "{\"type\":\"object\",\"properties\":{\"path\":{\"type\":\"string\"},\"content\":{\"type\":\"string\"}},\"required\":[\"path\",\"content\"],\"additionalProperties\":false}";
    public override AiRiskLevel BaseRisk => AiRiskLevel.Medium;

    public override string DescribeImpact(string argumentsJson)
    {
        if (!AiToolArguments.TryParseObject(argumentsJson, out var root, out _)) return Description;
        var path = AiToolArguments.GetString(root, "path", 1024) ?? string.Empty;
        var content = AiToolArguments.GetString(root, "content", 12001) ?? string.Empty;
        return $"将写入远程文件 {path}（{Encoding.UTF8.GetByteCount(content)} 字节）。";
    }

    public override async Task<AiToolExecutionResult> ExecuteAsync(AiToolHost host, string argumentsJson, CancellationToken cancellationToken = default)
    {
        if (!AiToolArguments.TryParseObject(argumentsJson, out var root, out var error))
            return AiToolParsing.Fail(error);
        if (!AiToolParsing.IsSafeRemotePath(AiToolArguments.GetString(root, "path", 1024), out var normalized))
            return AiToolParsing.Fail("path 必须是有效的远程文件路径。");
        var content = AiToolArguments.GetString(root, "content", 12001);
        if (content is null) return AiToolParsing.Fail("缺少 content 参数。");
        if (content.Length > 12000) return AiToolParsing.Fail("content 超过 12000 字符上限。");
        IFileBackend? backend;
        try { backend = await host.GetFileBackendAsync(cancellationToken); }
        catch (Exception ex) when (ex is not OperationCanceledException) { return AiToolParsing.Fail("无法获取文件后端：" + ex.Message); }
        if (backend is null) return AiToolParsing.Fail("没有已连接的 SSH 会话文件后端。");
        var temp = Path.Combine(Path.GetTempPath(), "attoy-ai-sftp-write-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            normalized = backend.Normalize(normalized);
            await File.WriteAllTextAsync(temp, content, new UTF8Encoding(false), cancellationToken);
            await backend.UploadAsync(temp, normalized, null, cancellationToken);
            return new AiToolExecutionResult(true, $"已写入 {normalized}（{Encoding.UTF8.GetByteCount(content)} 字节）。");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or InvalidOperationException)
        {
            return AiToolParsing.Fail("写入文件失败：" + ex.Message);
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
    public override string Description => "删除当前 SSH 会话文件后端中的一个文件或目录（目录递归删除；高风险，需要审批）。";
    public override string ParametersJsonSchema => "{\"type\":\"object\",\"properties\":{\"path\":{\"type\":\"string\"}},\"required\":[\"path\"],\"additionalProperties\":false}";
    public override AiRiskLevel BaseRisk => AiRiskLevel.High;

    public override string DescribeImpact(string argumentsJson)
    {
        if (!AiToolArguments.TryParseObject(argumentsJson, out var root, out _)) return Description;
        var path = AiToolArguments.GetString(root, "path", 1024) ?? string.Empty;
        return $"将删除远程条目 {path}（目录会递归删除）。";
    }

    public override async Task<AiToolExecutionResult> ExecuteAsync(AiToolHost host, string argumentsJson, CancellationToken cancellationToken = default)
    {
        if (!AiToolArguments.TryParseObject(argumentsJson, out var root, out var error))
            return AiToolParsing.Fail(error);
        if (!AiToolParsing.IsSafeRemotePath(AiToolArguments.GetString(root, "path", 1024), out var normalized))
            return AiToolParsing.Fail("拒绝删除根目录或无效路径。");
        IFileBackend? backend;
        try { backend = await host.GetFileBackendAsync(cancellationToken); }
        catch (Exception ex) when (ex is not OperationCanceledException) { return AiToolParsing.Fail("无法获取文件后端：" + ex.Message); }
        if (backend is null) return AiToolParsing.Fail("没有已连接的 SSH 会话文件后端。");
        try
        {
            normalized = backend.Normalize(normalized);
            var parent = backend.Parent(normalized);
            var name = RemotePath.FileName(normalized);
            var entries = await backend.ListAsync(parent, cancellationToken);
            var entry = entries.FirstOrDefault(item =>
                string.Equals(item.Name, name, StringComparison.Ordinal) ||
                string.Equals(backend.Normalize(item.FullPath), normalized, StringComparison.Ordinal));
            if (entry is null) return AiToolParsing.Fail($"远程条目不存在：{normalized}");
            await backend.DeleteAsync(entry, cancellationToken);
            return new AiToolExecutionResult(true, $"已删除 {normalized}（{entry.Kind}）。");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or InvalidOperationException)
        {
            return AiToolParsing.Fail("删除失败：" + ex.Message);
        }
    }
}

public sealed class HostEditTool : AiTool
{
    public override string Name => "host_edit";
    public override string Description => "修改保存主机的基础组织字段（label/group/tags/notes）；不接收密码、密钥或其他机密字段，高风险需要审批。";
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
        return $"将修改主机 {hostId} 的字段：{(fields.Count == 0 ? "无" : string.Join("/", fields))}。";
    }

    public override Task<AiToolExecutionResult> ExecuteAsync(AiToolHost host, string argumentsJson, CancellationToken cancellationToken = default)
    {
        if (!AiToolArguments.TryParseObject(argumentsJson, out var root, out var error))
            return Task.FromResult(AiToolParsing.Fail(error));
        var hostId = AiToolArguments.GetString(root, "hostId", 128)?.Trim();
        if (string.IsNullOrWhiteSpace(hostId)) return Task.FromResult(AiToolParsing.Fail("缺少 hostId 参数。"));
        var catalog = host.Services.Hosts;
        var current = catalog.Get(hostId);
        if (current is null) return Task.FromResult(AiToolParsing.Fail($"主机不存在：{hostId}"));
        var revision = catalog.GetRevision(hostId);
        if (revision is null) return Task.FromResult(AiToolParsing.Fail($"主机不存在：{hostId}"));

        string? label = current.Label;
        if (root.TryGetProperty("label", out var labelElement))
        {
            if (labelElement.ValueKind != JsonValueKind.String) return Task.FromResult(AiToolParsing.Fail("label 必须是字符串。"));
            label = labelElement.GetString();
        }
        var group = current.Group;
        if (root.TryGetProperty("group", out var groupElement))
        {
            if (groupElement.ValueKind != JsonValueKind.String) return Task.FromResult(AiToolParsing.Fail("group 必须是字符串。"));
            group = groupElement.GetString() ?? string.Empty;
        }
        var notes = current.Notes;
        if (root.TryGetProperty("notes", out var notesElement))
        {
            if (notesElement.ValueKind != JsonValueKind.String) return Task.FromResult(AiToolParsing.Fail("notes 必须是字符串。"));
            notes = notesElement.GetString() ?? string.Empty;
        }
        var tags = current.Tags;
        if (root.TryGetProperty("tags", out var tagsElement))
        {
            if (tagsElement.ValueKind != JsonValueKind.Array) return Task.FromResult(AiToolParsing.Fail("tags 必须是字符串数组。"));
            var parsed = new List<string>();
            foreach (var item in tagsElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String) return Task.FromResult(AiToolParsing.Fail("tags 必须是字符串数组。"));
                var tag = item.GetString()?.Trim() ?? string.Empty;
                if (tag.Length > 64 || tag.Any(char.IsControl)) return Task.FromResult(AiToolParsing.Fail("tag 过长或包含控制字符。"));
                if (tag.Length > 0 && !parsed.Contains(tag, StringComparer.Ordinal)) parsed.Add(tag);
                if (parsed.Count > 32) return Task.FromResult(AiToolParsing.Fail("tags 最多 32 个。"));
            }
            tags = parsed;
        }
        try
        {
            var updated = current with { Label = label ?? string.Empty, Group = group, Tags = tags, Notes = notes };
            var saved = catalog.Update(updated, revision);
            return Task.FromResult(new AiToolExecutionResult(true,
                $"已更新主机 {saved.Label}（ID {saved.Id}）：分组「{saved.Group}」，标签 {saved.Tags.Count} 个，备注 {saved.Notes.Length} 字符。"));
        }
        catch (Exception ex) when (ex is HostValidationException or HostNotFoundException or ConfigConflictException)
        {
            return Task.FromResult(AiToolParsing.Fail("修改主机失败：" + ex.Message));
        }
    }
}

public sealed class SettingsSetTool : AiTool
{
    public override string Name => "settings_set";
    public override string Description => "修改一个已注册设置项的 JSON 值（键与类型由注册表校验；需要审批）。";
    public override string ParametersJsonSchema => "{\"type\":\"object\",\"properties\":{\"key\":{\"type\":\"string\"},\"valueJson\":{\"type\":\"string\",\"description\":\"设置值 JSON 文本，例如 12000 或 \\\"dark\\\"\"}},\"required\":[\"key\",\"valueJson\"],\"additionalProperties\":false}";
    public override AiRiskLevel BaseRisk => AiRiskLevel.Medium;

    public override string DescribeImpact(string argumentsJson)
    {
        if (!AiToolArguments.TryParseObject(argumentsJson, out var root, out _)) return Description;
        var key = AiToolArguments.GetString(root, "key", 128) ?? string.Empty;
        var value = AiToolArguments.GetString(root, "valueJson", 200) ?? string.Empty;
        return $"将修改设置 {key} = {AiToolParsing.Format(value, 120)}。";
    }

    public override Task<AiToolExecutionResult> ExecuteAsync(AiToolHost host, string argumentsJson, CancellationToken cancellationToken = default)
    {
        if (!AiToolArguments.TryParseObject(argumentsJson, out var root, out var error))
            return Task.FromResult(AiToolParsing.Fail(error));
        var key = AiToolArguments.GetString(root, "key", 256)?.Trim();
        if (string.IsNullOrWhiteSpace(key)) return Task.FromResult(AiToolParsing.Fail("缺少 key 参数。"));
        var valueJson = AiToolArguments.GetString(root, "valueJson", 4001);
        if (valueJson is null) return Task.FromResult(AiToolParsing.Fail("缺少 valueJson 参数。"));
        if (valueJson.Length > 4000) return Task.FromResult(AiToolParsing.Fail("valueJson 超过 4000 字符上限。"));
        try
        {
            using var doc = JsonDocument.Parse(valueJson);
            host.Services.Settings.SetJson(key, Encoding.UTF8.GetBytes(valueJson));
            var saved = Encoding.UTF8.GetString(host.Services.Settings.GetRaw(key));
            if (saved.Length > 200) saved = saved[..200] + "…";
            return Task.FromResult(new AiToolExecutionResult(true, $"已设置 {key} = {saved}"));
        }
        catch (JsonException ex)
        {
            return Task.FromResult(AiToolParsing.Fail("valueJson 不是合法 JSON：" + ex.Message));
        }
        catch (Exception ex) when (ex is SettingException or ConfigConflictException or ArgumentException)
        {
            return Task.FromResult(AiToolParsing.Fail("设置失败：" + ex.Message));
        }
    }
}
