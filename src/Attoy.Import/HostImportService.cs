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

    public HostImportApplyResult ImportWithPassword(string importerId, string path, string? masterPassword = null,
        bool confirmPlaintext = false, Func<Host, string, bool>? saveCredential = null)
    {
        var importer = FindImporter(importerId) ?? throw new ArgumentException($"unknown importer: {importerId}", nameof(importerId));
        HostImportParseResult parsed;
        if (importer is IUnlockableHostImporter unlockable && unlockable.RequiresPassword(path))
        {
            if (string.IsNullOrEmpty(masterPassword))
                return new HostImportApplyResult(0, 0, 0, ["需要解锁密码才能读取保存的登录信息。"], ["需要解锁密码"]);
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
            messages.Add($"检测到 {plainCount} 个保存的密码；未经确认已跳过密码，仅导入主机。");
            parsed = parsed with { Entries = parsed.Entries.Select(e => e with { PasswordCandidate = null }).ToList() };
        }
        else if (plainCount > 0 && confirmPlaintext && saveCredential is null)
        {
            messages.Add("保险库未解锁或不可用，无法安全保存密码；已仅导入主机并丢弃明文密码。");
            parsed = parsed with { Entries = parsed.Entries.Select(e => e with { PasswordCandidate = null }).ToList() };
        }
        var applied = ApplyInternal(parsed, confirmPlaintext ? saveCredential : null);
        messages.AddRange(applied.Messages);
        if (applied.StoredCredentials > 0)
            messages.Add($"已将 {applied.StoredCredentials} 个导入密码存入保险库（主机记录仅保存引用）。");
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
                                messages.Add($"密码已存入保险库，但无法更新主机 {saved.Label} 的凭据引用：{ex.Message}");
                            }
                        }
                        else messages.Add($"无法将 {saved.Label} 的密码写入保险库，已保留主机但不保存密码。");
                    }
                    catch (Exception ex)
                    {
                        messages.Add($"保存 {saved.Label} 的导入密码失败：{ex.Message}");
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
        return new HostImportApplyResult(added, skipped, updated, messages, parsed.Warnings, storedCredentials);
    }
}
