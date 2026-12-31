using Attoy.Core.Hosts;
using Attoy.Core.I18n;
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

    public HostImportApplyResult ImportWithPassword(string importerId, string path, string? masterPassword = null,
        bool confirmPlaintext = false, Func<Host, string, bool>? saveCredential = null)
    {
        var importer = FindImporter(importerId) ?? throw new ArgumentException($"unknown importer: {importerId}", nameof(importerId));
        HostImportParseResult parsed;
        if (importer is IUnlockableHostImporter unlockable && unlockable.RequiresPassword(path))
        {
            if (string.IsNullOrEmpty(masterPassword))
                return new HostImportApplyResult(0, 0, 0, [Localization.TCurrent("i18n.import.service.password_required_message")], [Localization.TCurrent("i18n.import.service.password_required_warning")]);
            parsed = unlockable.ParseWithPassword(path, masterPassword);
        }
        else parsed = importer.Parse(path);
        return ApplyWithCandidates(parsed, confirmPlaintext, saveCredential);
    }

    public HostImportApplyResult Apply(HostImportParseResult parsed) => ApplyWithCandidates(parsed, false, null);

    private HostImportApplyResult ApplyWithCandidates(HostImportParseResult parsed, bool confirmPlaintext,
        Func<Host, string, bool>? saveCredential)
    {
        var messages = new List<string>(parsed.Warnings);
        var plainCount = parsed.Entries.Count(entry => !string.IsNullOrEmpty(entry.PasswordCandidate));
        if (plainCount > 0 && !confirmPlaintext)
        {
            messages.Add(Localization.FormatCurrent("i18n.import.service.plaintext_skipped", plainCount));
            parsed = parsed with { Entries = parsed.Entries.Select(e => e with { PasswordCandidate = null }).ToList() };
        }
        else if (plainCount > 0 && confirmPlaintext && saveCredential is null)
        {
            messages.Add(Localization.TCurrent("i18n.import.service.vault_unavailable"));
            parsed = parsed with { Entries = parsed.Entries.Select(e => e with { PasswordCandidate = null }).ToList() };
        }
        var applied = ApplyInternal(parsed, confirmPlaintext ? saveCredential : null);
        messages.AddRange(applied.Messages);
        if (applied.StoredCredentials > 0)
            messages.Add(Localization.FormatCurrent("i18n.import.service.credentials_stored", applied.StoredCredentials));
        return applied with { Messages = messages };
    }

    /// <summary>Applies already parsed entries; existing hosts with the same stable id are skipped.</summary>
    private HostImportApplyResult ApplyInternal(HostImportParseResult parsed, Func<Host, string, bool>? saveCredential)
    {
        var messages = new List<string>(parsed.Warnings);
        var added = 0;
        var updated = 0;
        var skipped = parsed.Skipped;
        var storedCredentials = 0;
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
                if (!string.IsNullOrEmpty(entry.PasswordCandidate) && saveCredential is not null)
                {
                    try
                    {
                        if (saveCredential(saved, entry.PasswordCandidate))
                        {
                            storedCredentials++;
                            try
                            {
                                var withReference = saved with { CredentialId = HostCredentialSecret.VaultName(saved.Id) };
                                _catalog.Update(withReference);
                                importedByLabel[saved.Label] = withReference;
                            }
                            catch (Exception ex) when (ex is HostValidationException or ConfigConflictException or HostNotFoundException)
                            {
                                messages.Add(Localization.FormatCurrent("i18n.import.service.credential_ref_update_failed", saved.Label, ex.Message));
                            }
                        }
                        else messages.Add(Localization.FormatCurrent("i18n.import.service.credential_store_failed", saved.Label));
                    }
                    catch (Exception ex)
                    {
                        messages.Add(Localization.FormatCurrent("i18n.import.service.credential_save_error", saved.Label, ex.Message));
                    }
                }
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
                messages.Add(Localization.FormatCurrent("i18n.import.service.skip_invalid_host", candidate.Label, string.Join(Localization.TCurrent("i18n.import.common.list_separator"), ex.Errors)));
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
                messages.Add(Localization.FormatCurrent("i18n.import.service.jump_host_set_failed", host.Label, alias, ex.Message));
            }
        }
        return new HostImportApplyResult(added, skipped, updated, messages, parsed.Warnings, storedCredentials);
    }
}
