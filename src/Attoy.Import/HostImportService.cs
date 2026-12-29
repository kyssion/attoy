using Attoy.Core.Hosts;
using Attoy.Core.Records;

namespace Attoy.Import;

/// <summary>Applies parsed hosts into the catalog with deduplication and optional ProxyJump alias mapping.</summary>
public sealed class HostImportService
{
    private readonly HostCatalog _catalog;
    private readonly IReadOnlyList<IHostImporter> _importers;

    public HostImportService(HostCatalog catalog, IEnumerable<IHostImporter>? importers = null)
    {
        _catalog = catalog;
        _importers = (importers ?? BuiltIn).ToList();
    }

    public static IReadOnlyList<IHostImporter> BuiltIn { get; } =
    [
        new OpenSshConfigParser(),
        new PuTTYImporter(),
        new XshellImporter(),
        new MobaXtermImporter(),
        new WinScpImporter(),
        new WindTermImporter(),
        new ElectermImporter(),
        new TabbyImporter(),
        new ExcelHostImporter(),
        new SecureCrtImporter(),
        new FinalShellImporter(),
        new XterminalImporter(),
        new XpipeImporter(),
        new UniTermImporter(),
        new NetcattyImporter(),
        new RemoteDesktopManagerImporter(),
        new MRemoteNgImporter(),
    ];

    public IHostImporter? FindImporter(string id) =>
        _importers.FirstOrDefault(i => i.Id.Equals(id, StringComparison.OrdinalIgnoreCase) ||
                                       i.DisplayName.Equals(id, StringComparison.OrdinalIgnoreCase));

    public HostImportParseResult Parse(string importerId, string path)
    {
        var importer = FindImporter(importerId) ?? throw new ArgumentException($"unknown importer: {importerId}", nameof(importerId));
        return importer.Parse(path);
    }

    public HostImportApplyResult Import(string importerId, string path) => Apply(Parse(importerId, path));

    /// <summary>Applies already parsed entries; existing hosts with the same stable id are skipped.</summary>
    public HostImportApplyResult Apply(HostImportParseResult parsed)
    {
        var messages = new List<string>(parsed.Warnings);
        var added = 0;
        var updated = 0;
        var skipped = parsed.Skipped;
        var importedByLabel = new Dictionary<string, Host>(StringComparer.OrdinalIgnoreCase);
        foreach (var existing in _catalog.List())
            importedByLabel.TryAdd(existing.Label, existing);
        var pendingJump = new List<(Host Host, string Alias)>();
        foreach (var entry in parsed.Entries)
        {
            var candidate = entry.Host with { Id = string.Empty };
            var id = HostId.Create(candidate.Protocol, candidate.Address, candidate.Port, candidate.User);
            candidate = candidate with { Id = id };
            if (_catalog.Get(id) is not null)
            {
                skipped++;
                continue;
            }
            try
            {
                var saved = _catalog.Add(candidate);
                added++;
                importedByLabel.TryAdd(saved.Label, saved);
                if (!string.IsNullOrWhiteSpace(entry.ProxyJumpAlias))
                    pendingJump.Add((saved, entry.ProxyJumpAlias));
            }
            catch (HostAlreadyExistsException)
            {
                skipped++;
            }
            catch (HostValidationException ex)
            {
                skipped++;
                messages.Add($"跳过 {candidate.Label}: {string.Join("；", ex.Errors)}");
            }
        }
        foreach (var (host, alias) in pendingJump)
        {
            if (!importedByLabel.TryGetValue(alias, out var jump) || jump.Id == host.Id) continue;
            try
            {
                var current = _catalog.Get(host.Id);
                if (current is null || !string.IsNullOrEmpty(current.JumpHostId)) continue;
                _catalog.Update(current with { JumpHostId = jump.Id });
                updated++;
            }
            catch (Exception ex) when (ex is HostValidationException or ConfigConflictException or HostNotFoundException)
            {
                messages.Add($"无法为 {host.Label} 设置跳板 {alias}: {ex.Message}");
            }
        }
        return new HostImportApplyResult(added, skipped, updated, messages, parsed.Warnings);
    }
}
