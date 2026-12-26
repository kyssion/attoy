using System.Text;
using Attoy.Ai;
using Attoy.Core.Settings;

namespace Attoy.App.Services;

internal static class AiTransferPaths
{
    public const long MaxTransferBytes = 100L * 1024 * 1024;

    public static bool TryResolveLocal(string? rootText, string? localPath, out string fullPath, out string error)
    {
        fullPath = string.Empty;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(rootText))
        {
            error = "未配置 AI 本机传输根目录（设置 → AI 助手 → 本机传输根目录）；上传/下载工具已禁用。";
            return false;
        }
        var input = (localPath ?? string.Empty).Trim();
        if (input.Length == 0 || input.IndexOfAny(['\0', '\r', '\n']) >= 0)
        {
            error = "local_path 不能为空或包含控制字符。";
            return false;
        }
        string rootFull, candidate;
        try
        {
            rootFull = Path.GetFullPath(rootText.Trim());
            candidate = Path.IsPathRooted(input) ? Path.GetFullPath(input) : Path.GetFullPath(Path.Combine(rootFull, input));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            error = "本机路径无效：" + ex.Message;
            return false;
        }
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var rootWithSeparator = rootFull.EndsWith(Path.DirectorySeparatorChar) ? rootFull : rootFull + Path.DirectorySeparatorChar;
        if (!candidate.StartsWith(rootWithSeparator, comparison))
        {
            error = "local_path 超出已授权的本机传输根目录，已拒绝。";
            return false;
        }
        if (IsSymlink(candidate))
        {
            error = "拒绝通过符号链接访问本机传输路径。";
            return false;
        }
        fullPath = candidate;
        return true;
    }

    private static bool IsSymlink(string path)
    {
        try
        {
            if (File.Exists(path)) return new FileInfo(path).LinkTarget is not null;
            if (Directory.Exists(path)) return new DirectoryInfo(path).LinkTarget is not null;
            return false;
        }
        catch (Exception) { return false; }
    }
}

public sealed class SftpUploadTool : AiTool
{
    public override string Name => "sftp_upload";
    public override string Description => "将已授权本机传输根目录内的文件上传到当前 SSH 会话文件后端；需要审批，且 local_path 必须在设置→AI 助手的本机传输根目录内。";
    public override string ParametersJsonSchema => "{\"type\":\"object\",\"properties\":{\"local_path\":{\"type\":\"string\"},\"remote_path\":{\"type\":\"string\"}},\"required\":[\"local_path\",\"remote_path\"],\"additionalProperties\":false}";
    public override AiRiskLevel BaseRisk => AiRiskLevel.Medium;

    public override string DescribeImpact(string argumentsJson)
    {
        if (!AiToolArguments.TryParseObject(argumentsJson, out var root, out _)) return Description;
        var local = AiToolArguments.GetString(root, "local_path", 1024) ?? string.Empty;
        var remote = AiToolArguments.GetString(root, "remote_path", 1024) ?? string.Empty;
        return $"将上传本机文件 {local} 到远程 {remote}。";
    }

    public override async Task<AiToolExecutionResult> ExecuteAsync(AiToolHost host, string argumentsJson, CancellationToken cancellationToken = default)
    {
        if (!AiToolArguments.TryParseObject(argumentsJson, out var root, out var error))
            return AiToolParsing.Fail(error);
        if (!AiToolParsing.IsSafeRemotePath(AiToolArguments.GetString(root, "remote_path", 1024), out var remote))
            return AiToolParsing.Fail("remote_path 必须是有效的远程文件路径。");
        var rootSetting = host.Services.Settings.GetString("ai_transfer_root");
        if (!AiTransferPaths.TryResolveLocal(rootSetting, AiToolArguments.GetString(root, "local_path", 1024), out var localFull, out error))
            return AiToolParsing.Fail(error);
        if (!File.Exists(localFull)) return AiToolParsing.Fail($"本机文件不存在：{localFull}");
        var info = new FileInfo(localFull);
        if (info.Length > AiTransferPaths.MaxTransferBytes) return AiToolParsing.Fail("本机文件超过 100 MiB 上传上限。");
        IFileBackend? backend;
        try { backend = await host.GetFileBackendAsync(cancellationToken); }
        catch (Exception ex) when (ex is not OperationCanceledException) { return AiToolParsing.Fail("无法获取文件后端：" + ex.Message); }
        if (backend is null) return AiToolParsing.Fail("没有已连接的 SSH 会话文件后端。");
        try
        {
            remote = backend.Normalize(remote);
            await backend.UploadAsync(localFull, remote, null, cancellationToken);
            return new AiToolExecutionResult(true, $"已上传 {localFull} → {remote}（{info.Length} 字节）。");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or InvalidOperationException)
        {
            return AiToolParsing.Fail("上传失败：" + ex.Message);
        }
    }
}

public sealed class SftpDownloadTool : AiTool
{
    public override string Name => "sftp_download";
    public override string Description => "从当前 SSH 会话文件后端下载文件到已授权本机传输根目录内；需要审批，目标文件已存在时拒绝覆盖。";
    public override string ParametersJsonSchema => "{\"type\":\"object\",\"properties\":{\"remote_path\":{\"type\":\"string\"},\"local_path\":{\"type\":\"string\"}},\"required\":[\"remote_path\",\"local_path\"],\"additionalProperties\":false}";
    public override AiRiskLevel BaseRisk => AiRiskLevel.Medium;

    public override string DescribeImpact(string argumentsJson)
    {
        if (!AiToolArguments.TryParseObject(argumentsJson, out var root, out _)) return Description;
        var remote = AiToolArguments.GetString(root, "remote_path", 1024) ?? string.Empty;
        var local = AiToolArguments.GetString(root, "local_path", 1024) ?? string.Empty;
        return $"将下载远程文件 {remote} 到本机 {local}。";
    }

    public override async Task<AiToolExecutionResult> ExecuteAsync(AiToolHost host, string argumentsJson, CancellationToken cancellationToken = default)
    {
        if (!AiToolArguments.TryParseObject(argumentsJson, out var root, out var error))
            return AiToolParsing.Fail(error);
        if (!AiToolParsing.IsSafeRemotePath(AiToolArguments.GetString(root, "remote_path", 1024), out var remote))
            return AiToolParsing.Fail("remote_path 必须是有效的远程文件路径。");
        var rootSetting = host.Services.Settings.GetString("ai_transfer_root");
        if (!AiTransferPaths.TryResolveLocal(rootSetting, AiToolArguments.GetString(root, "local_path", 1024), out var localFull, out error))
            return AiToolParsing.Fail(error);
        if (File.Exists(localFull) || Directory.Exists(localFull))
            return AiToolParsing.Fail($"本机目标已存在，拒绝覆盖：{localFull}");
        IFileBackend? backend;
        try { backend = await host.GetFileBackendAsync(cancellationToken); }
        catch (Exception ex) when (ex is not OperationCanceledException) { return AiToolParsing.Fail("无法获取文件后端：" + ex.Message); }
        if (backend is null) return AiToolParsing.Fail("没有已连接的 SSH 会话文件后端。");
        try
        {
            remote = backend.Normalize(remote);
            var parent = backend.Parent(remote);
            var name = RemotePath.FileName(remote);
            var entries = await backend.ListAsync(parent, cancellationToken);
            var entry = entries.FirstOrDefault(item =>
                string.Equals(item.Name, name, StringComparison.Ordinal) ||
                string.Equals(backend.Normalize(item.FullPath), remote, StringComparison.Ordinal));
            if (entry is null) return AiToolParsing.Fail($"远程文件不存在：{remote}");
            if (entry.Kind != FileEntryKind.File) return AiToolParsing.Fail($"拒绝下载非普通文件：{remote}（{entry.Kind}）");
            if (entry.Size > AiTransferPaths.MaxTransferBytes) return AiToolParsing.Fail("远程文件超过 100 MiB 下载上限。");
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(localFull)!);
            await backend.DownloadAsync(remote, localFull, null, cancellationToken);
            var size = new FileInfo(localFull).Length;
            return new AiToolExecutionResult(true, $"已下载 {remote} → {localFull}（{size} 字节）。");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or InvalidOperationException)
        {
            return AiToolParsing.Fail("下载失败：" + ex.Message);
        }
    }
}
