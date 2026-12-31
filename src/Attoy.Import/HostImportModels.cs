using Attoy.Core.Hosts;
using Attoy.Core.I18n;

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
    IReadOnlyList<string> Warnings,
    int StoredCredentials = 0)
{
    public string Summary =>
        Localization.FormatCurrent("i18n.import.summary.base", Added, Skipped, Updated) +
        (StoredCredentials > 0 ? Localization.FormatCurrent("i18n.import.summary.credentials", StoredCredentials) : string.Empty) +
        (Warnings.Count > 0 ? Localization.FormatCurrent("i18n.import.summary.warnings", Warnings.Count) : string.Empty);
}

public interface IHostImporter
{
    string Id { get; }
    string DisplayName { get; }
    HostImportParseResult Parse(string path);
}
