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
            error = Localization.TCurrent("i18n.ai_tools.transfer_root_unconfigured");
            return false;
        }
        var input = (localPath ?? string.Empty).Trim();
        if (input.Length == 0 || input.IndexOfAny(['\0', '\r', '\n']) >= 0)
        {
            error = Localization.TCurrent("i18n.ai_tools.transfer_local_path_invalid_chars");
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
            error = Localization.FormatCurrent("i18n.ai_tools.transfer_local_path_invalid", ex.Message);
            return false;
        }
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var rootWithSeparator = rootFull.EndsWith(Path.DirectorySeparatorChar) ? rootFull : rootFull + Path.DirectorySeparatorChar;
        if (!candidate.StartsWith(rootWithSeparator, comparison))
        {
            error = Localization.TCurrent("i18n.ai_tools.transfer_local_path_outside_root");
            return false;
        }
        if (IsSymlink(candidate))
        {
            error = Localization.TCurrent("i18n.ai_tools.transfer_symlink_rejected");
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
    public override string Description => Localization.TCurrent("i18n.ai_tools.sftp_upload_description");
    public override string ParametersJsonSchema => "{\"type\":\"object\",\"properties\":{\"local_path\":{\"type\":\"string\"},\"remote_path\":{\"type\":\"string\"}},\"required\":[\"local_path\",\"remote_path\"],\"additionalProperties\":false}";
    public override AiRiskLevel BaseRisk => AiRiskLevel.Medium;

    public override string DescribeImpact(string argumentsJson)
    {
        if (!AiToolArguments.TryParseObject(argumentsJson, out var root, out _)) return Description;
        var local = AiToolArguments.GetString(root, "local_path", 1024) ?? string.Empty;
        var remote = AiToolArguments.GetString(root, "remote_path", 1024) ?? string.Empty;
        return Localization.FormatCurrent("i18n.ai_tools.sftp_upload_impact", local, remote);
    }

    public override async Task<AiToolExecutionResult> ExecuteAsync(AiToolHost host, string argumentsJson, CancellationToken cancellationToken = default)
    {
        if (!AiToolArguments.TryParseObject(argumentsJson, out var root, out var error))
            return AiToolParsing.Fail(error);
        if (!AiToolParsing.IsSafeRemotePath(AiToolArguments.GetString(root, "remote_path", 1024), out var remote))
            return AiToolParsing.Fail(Localization.TCurrent("i18n.ai_tools.invalid_remote_path_param"));
        var rootSetting = host.Services.Settings.GetString("ai_transfer_root");
        if (!AiTransferPaths.TryResolveLocal(rootSetting, AiToolArguments.GetString(root, "local_path", 1024), out var localFull, out error))
            return AiToolParsing.Fail(error);
        if (!File.Exists(localFull)) return AiToolParsing.Fail(Localization.FormatCurrent("i18n.ai_tools.transfer_local_file_not_found", localFull));
        var info = new FileInfo(localFull);
        if (info.Length > AiTransferPaths.MaxTransferBytes) return AiToolParsing.Fail(Localization.TCurrent("i18n.ai_tools.transfer_local_file_too_large"));
        IFileBackend? backend;
        try { backend = await host.GetFileBackendAsync(cancellationToken); }
        catch (Exception ex) when (ex is not OperationCanceledException) { return AiToolParsing.Fail(Localization.FormatCurrent("i18n.ai_tools.file_backend_unavailable", ex.Message)); }
        if (backend is null) return AiToolParsing.Fail(Localization.TCurrent("i18n.ai_tools.no_ssh_file_backend"));
        try
        {
            remote = backend.Normalize(remote);
            await backend.UploadAsync(localFull, remote, null, cancellationToken);
            return new AiToolExecutionResult(true, Localization.FormatCurrent("i18n.ai_tools.sftp_upload_done", localFull, remote, info.Length));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or InvalidOperationException)
        {
            return AiToolParsing.Fail(Localization.FormatCurrent("i18n.ai_tools.sftp_upload_failed", ex.Message));
        }
    }
}

public sealed class SftpDownloadTool : AiTool
{
    public override string Name => "sftp_download";
    public override string Description => Localization.TCurrent("i18n.ai_tools.sftp_download_description");
    public override string ParametersJsonSchema => "{\"type\":\"object\",\"properties\":{\"remote_path\":{\"type\":\"string\"},\"local_path\":{\"type\":\"string\"}},\"required\":[\"remote_path\",\"local_path\"],\"additionalProperties\":false}";
    public override AiRiskLevel BaseRisk => AiRiskLevel.Medium;

    public override string DescribeImpact(string argumentsJson)
    {
        if (!AiToolArguments.TryParseObject(argumentsJson, out var root, out _)) return Description;
        var remote = AiToolArguments.GetString(root, "remote_path", 1024) ?? string.Empty;
        var local = AiToolArguments.GetString(root, "local_path", 1024) ?? string.Empty;
        return Localization.FormatCurrent("i18n.ai_tools.sftp_download_impact", remote, local);
    }

    public override async Task<AiToolExecutionResult> ExecuteAsync(AiToolHost host, string argumentsJson, CancellationToken cancellationToken = default)
    {
        if (!AiToolArguments.TryParseObject(argumentsJson, out var root, out var error))
            return AiToolParsing.Fail(error);
        if (!AiToolParsing.IsSafeRemotePath(AiToolArguments.GetString(root, "remote_path", 1024), out var remote))
            return AiToolParsing.Fail(Localization.TCurrent("i18n.ai_tools.invalid_remote_path_param"));
        var rootSetting = host.Services.Settings.GetString("ai_transfer_root");
        if (!AiTransferPaths.TryResolveLocal(rootSetting, AiToolArguments.GetString(root, "local_path", 1024), out var localFull, out error))
            return AiToolParsing.Fail(error);
        if (File.Exists(localFull) || Directory.Exists(localFull))
            return AiToolParsing.Fail(Localization.FormatCurrent("i18n.ai_tools.transfer_target_exists", localFull));
        IFileBackend? backend;
        try { backend = await host.GetFileBackendAsync(cancellationToken); }
        catch (Exception ex) when (ex is not OperationCanceledException) { return AiToolParsing.Fail(Localization.FormatCurrent("i18n.ai_tools.file_backend_unavailable", ex.Message)); }
        if (backend is null) return AiToolParsing.Fail(Localization.TCurrent("i18n.ai_tools.no_ssh_file_backend"));
        try
        {
            remote = backend.Normalize(remote);
            var parent = backend.Parent(remote);
            var name = RemotePath.FileName(remote);
            var entries = await backend.ListAsync(parent, cancellationToken);
            var entry = entries.FirstOrDefault(item =>
                string.Equals(item.Name, name, StringComparison.Ordinal) ||
                string.Equals(backend.Normalize(item.FullPath), remote, StringComparison.Ordinal));
            if (entry is null) return AiToolParsing.Fail(Localization.FormatCurrent("i18n.ai_tools.remote_file_not_found", remote));
            if (entry.Kind != FileEntryKind.File) return AiToolParsing.Fail(Localization.FormatCurrent("i18n.ai_tools.sftp_download_non_regular", remote, entry.Kind));
            if (entry.Size > AiTransferPaths.MaxTransferBytes) return AiToolParsing.Fail(Localization.TCurrent("i18n.ai_tools.transfer_remote_file_too_large"));
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(localFull)!);
            await backend.DownloadAsync(remote, localFull, null, cancellationToken);
            var size = new FileInfo(localFull).Length;
            return new AiToolExecutionResult(true, Localization.FormatCurrent("i18n.ai_tools.sftp_download_done", remote, localFull, size));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or InvalidOperationException)
        {
            return AiToolParsing.Fail(Localization.FormatCurrent("i18n.ai_tools.sftp_download_failed", ex.Message));
        }
    }
}
