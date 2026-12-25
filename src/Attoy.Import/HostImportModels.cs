using Attoy.Core.Hosts;

namespace Attoy.Import;

public sealed record ImportedHostEntry(
    Host Host,
    string Source,
    string? ProxyJumpAlias = null,
    string? PasswordCandidate = null);

public sealed record HostImportParseResult(
    IReadOnlyList<ImportedHostEntry> Entries,
    IReadOnlyList<string> Warnings,
    int Skipped = 0);

public sealed record HostImportApplyResult(
    int Added,
    int Skipped,
    int Updated,
    IReadOnlyList<string> Messages,
    IReadOnlyList<string> Warnings)
{
    public string Summary => $"新增 {Added} 台主机，跳过 {Skipped} 台，更新 {Updated} 台" +
        (Warnings.Count > 0 ? $"，{Warnings.Count} 条提示" : string.Empty);
}

public interface IHostImporter
{
    string Id { get; }
    string DisplayName { get; }
    HostImportParseResult Parse(string path);
}
