using System.Text;
using System.Text.Json;
using Attoy.Core.Hosts;
using Attoy.Core.I18n;
using Attoy.Core.Records;

namespace Attoy.Import;

public sealed record SshConfigSyncResult(
    int Imported,
    int Updated,
    int Exported,
    int Removed,
    int Unchanged,
    IReadOnlyList<string> Messages,
    string? BackupPath)
{
    public string Summary =>
        Localization.FormatCurrent("i18n.import.ssh_sync.summary_base", Imported, Updated, Exported, Removed, Unchanged) +
        (BackupPath is null ? string.Empty : Localization.TCurrent("i18n.import.ssh_sync.summary_backup"));
}

/// <summary>
/// Two-way sync between Attoy's host catalog and an OpenSSH config file.
/// App-created synced hosts live inside a managed block; user blocks are left in place
/// and imported once. All user content/comments outside the managed block are preserved.
/// </summary>
public sealed class SshConfigSyncService
{
    public const string BeginMarker = "# --- attoy: begin synced hosts";
    public const string EndMarker = "# --- attoy: end synced hosts";
    private const string AliasMapKey = "sshconfig.aliases";
    private readonly HostCatalog _catalog;
    private readonly IRecordStore _store;

    public SshConfigSyncService(HostCatalog catalog, IRecordStore store)
    {
        _catalog = catalog;
        _store = store;
    }

    public sealed record SyncMapping(string HostId, bool Managed);

    public SshConfigSyncResult Sync(string configPath, bool writeBack = true)
    {
        var text = File.Exists(configPath) ? File.ReadAllText(configPath) : string.Empty;
        return SyncText(configPath, text, writeBack, writeFile: writeBack);
    }

    public SshConfigSyncResult SyncText(string configPath, string text, bool writeBack, bool writeFile)
    {
        var messages = new List<string>();
        var (withoutManaged, managedText, hadBlock) = ExtractManagedBlock(text);
        var userBlocks = OpenSshConfigParser.ParseText(withoutManaged, Path.GetFileName(configPath));
        var managedBlocks = OpenSshConfigParser.ParseText(managedText, Path.GetFileName(configPath));
        var mapping = LoadMapping();
        var catalogHosts = _catalog.List().ToDictionary(h => h.Id, StringComparer.Ordinal);
        var imported = 0;
        var updated = 0;
        var unchanged = 0;
        var removed = 0;
        var fileAliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1) Read file hosts: user blocks + managed block. File values win on conflict.
        var parsedAll = new List<(ImportedHostEntry Entry, bool Managed)>();
        parsedAll.AddRange(userBlocks.Entries.Select(e => (e, false)));
        parsedAll.AddRange(managedBlocks.Entries.Select(e => (e, true)));
        foreach (var (entry, managed) in parsedAll)
        {
            var alias = entry.Host.Label;
            if (string.IsNullOrWhiteSpace(alias)) continue;
            fileAliases.Add(alias);
            var byId = HostId.Create(HostProtocol.Ssh, entry.Host.Address, entry.Host.Port, entry.Host.User);
            if (mapping.TryGetValue(alias, out var deletedMap) && !catalogHosts.ContainsKey(deletedMap.HostId))
            {
                // The app deleted this synced host; stop syncing it instead of re-importing it from the file.
                mapping.Remove(alias);
                if (managed) messages.Add(Localization.FormatCurrent("i18n.import.ssh_sync.removed_from_app", alias));
                continue;
            }
            if (mapping.TryGetValue(alias, out var existingMap) && catalogHosts.TryGetValue(existingMap.HostId, out var existing))
            {
                var desired = MergeFileFields(existing, entry.Host);
                if (!HostContentEquals(existing, desired))
                {
                    try
                    {
                        var saved = _catalog.Update(desired);
                        catalogHosts[saved.Id] = saved;
                        updated++;
                    }
                    catch (Exception ex) when (ex is HostValidationException or ConfigConflictException or HostNotFoundException)
                    {
                        messages.Add(Localization.FormatCurrent("i18n.import.ssh_sync.update_failed", alias, ex.Message));
                    }
                }
                else unchanged++;
                continue;
            }
            // A host with the same address/port/user may already exist; map to it instead of duplicating.
            if (catalogHosts.TryGetValue(byId, out var sameTarget))
            {
                mapping[alias] = new SyncMapping(sameTarget.Id, mapping.GetValueOrDefault(alias)?.Managed ?? managed);
                unchanged++;
                continue;
            }
            try
            {
                var saved = _catalog.Add(entry.Host with { Id = string.Empty });
                catalogHosts[saved.Id] = saved;
                mapping[alias] = new SyncMapping(saved.Id, managed);
                imported++;
            }
            catch (Exception ex) when (ex is HostValidationException or HostAlreadyExistsException)
            {
                messages.Add(Localization.FormatCurrent("i18n.import.ssh_sync.import_failed", alias, ex.Message));
            }
        }

        // 2) File no longer contains a mapped alias: keep the catalog host and stop syncing it.
        foreach (var (alias, map) in mapping.ToList())
        {
            if (fileAliases.Contains(alias)) continue;
            mapping.Remove(alias);
            removed++;
            messages.Add(Localization.FormatCurrent("i18n.import.ssh_sync.removed_from_ssh_config", alias));
        }

        // 3) Resolve/refresh ProxyJump references from parsed entries (single alias supported in Host).
        foreach (var (entry, _) in parsedAll)
        {
            if (string.IsNullOrWhiteSpace(entry.ProxyJumpAlias)) continue;
            if (!mapping.TryGetValue(entry.Host.Label, out var map) || !catalogHosts.TryGetValue(map.HostId, out var target)) continue;
            if (!mapping.TryGetValue(entry.ProxyJumpAlias, out var jumpMap) || jumpMap.HostId == target.Id) continue;
            var desired = target with { JumpHostId = jumpMap.HostId };
            if (desired.JumpHostId == target.JumpHostId) continue;
            try
            {
                var saved = _catalog.Update(desired);
                catalogHosts[saved.Id] = saved;
            }
            catch (Exception ex) when (ex is HostValidationException or ConfigConflictException or HostNotFoundException)
            {
                messages.Add(Localization.FormatCurrent("i18n.import.ssh_sync.proxy_jump_failed", entry.Host.Label, entry.ProxyJumpAlias, ex.Message));
            }
        }

        // 4) Write back app-managed hosts into the managed block; user-managed entries stay in place.
        var userAliases = new HashSet<string>(userBlocks.Entries.Select(e => e.Host.Label), StringComparer.OrdinalIgnoreCase);
        foreach (var host in catalogHosts.Values.Where(h => h.Protocol == HostProtocol.Ssh))
        {
            if (mapping.Values.Any(m => m.HostId == host.Id)) continue;
            var alias = string.IsNullOrWhiteSpace(host.Label) ? host.Address : host.Label.Trim();
            if (alias.Length == 0 || userAliases.Contains(alias))
            {
                if (alias.Length > 0) messages.Add(Localization.FormatCurrent("i18n.import.ssh_sync.alias_conflict", alias));
                continue;
            }
            var candidate = alias;
            var suffix = 2;
            while (mapping.ContainsKey(candidate)) candidate = $"{alias}-{suffix++}";
            mapping[candidate] = new SyncMapping(host.Id, true);
        }
        var exported = 0;
        var managedLines = new List<string>();
        var aliasToHost = mapping.ToDictionary(kv => kv.Value.HostId, kv => kv.Key, StringComparer.Ordinal);
        foreach (var (alias, map) in mapping.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (!map.Managed) continue;
            if (!catalogHosts.TryGetValue(map.HostId, out var host))
            {
                mapping.Remove(alias);
                continue;
            }
            // User blocks take precedence: do not write a duplicate Host for an alias managed by the user.
            if (userBlocks.Entries.Any(e => e.Host.Label.Equals(alias, StringComparison.OrdinalIgnoreCase)))
            {
                mapManagedFalse(mapping, alias);
                continue;
            }
            managedLines.AddRange(RenderHost(alias, host, aliasToHost));
            managedLines.Add(string.Empty);
            exported++;
        }
        var managedBlock = managedLines.Count == 0
            ? (hadBlock ? string.Empty : null)
            : BeginMarker + Environment.NewLine + string.Join(Environment.NewLine, managedLines).TrimEnd() + Environment.NewLine + EndMarker + Environment.NewLine;

        var newText = ReplaceManagedBlock(withoutManaged, managedBlock);
        var backupPath = $"{configPath}.attoy-backup";
        string? createdBackup = null;
        if (writeFile && newText != text)
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(configPath));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            if (File.Exists(configPath) && !File.Exists(backupPath))
            {
                File.Copy(configPath, backupPath, overwrite: false);
                createdBackup = backupPath;
            }
            var temp = configPath + ".attoy-tmp-" + Guid.NewGuid().ToString("N");
            File.WriteAllText(temp, newText, new UTF8Encoding(false));
            File.Move(temp, configPath, overwrite: true);
            if (!OperatingSystem.IsWindows())
            {
                try { File.SetUnixFileMode(configPath, UnixFileMode.UserRead | UnixFileMode.UserWrite); } catch (Exception) { }
            }
        }
        SaveMapping(mapping);
        return new SshConfigSyncResult(imported, updated, exported, removed, unchanged, messages, createdBackup);

        static void mapManagedFalse(Dictionary<string, SyncMapping> map, string alias)
        {
            if (map.TryGetValue(alias, out var m) && m.Managed) map[alias] = m with { Managed = false };
        }
    }

    private static Host MergeFileFields(Host existing, Host fileHost) => existing with
    {
        Label = fileHost.Label,
        Protocol = HostProtocol.Ssh,
        Address = fileHost.Address,
        Port = fileHost.Port,
        User = fileHost.User,
        IdentityFile = fileHost.IdentityFile ?? existing.IdentityFile,
        ProxyCommand = fileHost.ProxyCommand ?? existing.ProxyCommand,
        KeepAliveSeconds = fileHost.KeepAliveSeconds ?? existing.KeepAliveSeconds,
        KeepAliveCountMax = fileHost.KeepAliveCountMax ?? existing.KeepAliveCountMax,
        IdentitiesOnly = fileHost.IdentitiesOnly ?? existing.IdentitiesOnly,
        X11Forwarding = fileHost.X11Forwarding || existing.X11Forwarding,
        AgentForwarding = fileHost.AgentForwarding || existing.AgentForwarding,
        Environment = fileHost.Environment.Count > 0 ? fileHost.Environment : existing.Environment,
    };

    private static bool HostContentEquals(Host a, Host b) =>
        a.Label == b.Label && a.Protocol == b.Protocol && a.Address == b.Address && a.Port == b.Port &&
        a.User == b.User && a.IdentityFile == b.IdentityFile && a.ProxyCommand == b.ProxyCommand &&
        a.KeepAliveSeconds == b.KeepAliveSeconds && a.KeepAliveCountMax == b.KeepAliveCountMax &&
        a.IdentitiesOnly == b.IdentitiesOnly && a.X11Forwarding == b.X11Forwarding &&
        a.AgentForwarding == b.AgentForwarding && a.JumpHostId == b.JumpHostId &&
        a.Environment.Count == b.Environment.Count && a.Environment.All(p => b.Environment.TryGetValue(p.Key, out var v) && v == p.Value);

    private static IEnumerable<string> RenderHost(string alias, Host host, Dictionary<string, string> aliasToHost)
    {
        yield return $"Host {alias}";
        yield return $"    HostName {host.Address}";
        if (host.Port != 22) yield return $"    Port {host.Port}";
        if (!string.IsNullOrEmpty(host.User)) yield return $"    User {host.User}";
        if (!string.IsNullOrEmpty(host.IdentityFile)) yield return $"    IdentityFile \"{host.IdentityFile}\"";
        if (!string.IsNullOrEmpty(host.JumpHostId) && aliasToHost.TryGetValue(host.JumpHostId, out var jumpAlias))
            yield return $"    ProxyJump {jumpAlias}";
        if (!string.IsNullOrEmpty(host.ProxyCommand)) yield return $"    ProxyCommand {host.ProxyCommand}";
        if (host.KeepAliveSeconds is { } interval) yield return $"    ServerAliveInterval {interval}";
        if (host.KeepAliveCountMax is { } count) yield return $"    ServerAliveCountMax {count}";
        if (host.IdentitiesOnly is { } io) yield return $"    IdentitiesOnly {(io ? "yes" : "no")}";
        if (host.X11Forwarding) yield return "    ForwardX11 yes";
        if (host.AgentForwarding) yield return "    ForwardAgent yes";
        if (host.Environment.Count > 0)
            yield return "    SetEnv " + string.Join(',', host.Environment.Select(p => $"{p.Key}={QuoteIfNeeded(p.Value)}"));
    }

    private static string QuoteIfNeeded(string value) =>
        value.Any(ch => char.IsWhiteSpace(ch) || ch == ',') ? $"\"{value.Replace("\"", "\\\"")}\"" : value;

    public static (string WithoutManaged, string ManagedText, bool HadBlock) ExtractManagedBlock(string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n').ToList();
        var begin = lines.FindIndex(l => l.Trim() == BeginMarker);
        if (begin < 0) return (text, string.Empty, false);
        var end = lines.FindIndex(begin + 1, l => l.Trim() == EndMarker);
        if (end < 0) return (text, string.Empty, false);
        var managed = string.Join('\n', lines.Skip(begin + 1).Take(end - begin - 1));
        lines.RemoveRange(begin, end - begin + 1);
        var without = string.Join('\n', lines);
        return (without, managed, true);
    }

    private static string ReplaceManagedBlock(string withoutManaged, string? managedBlock)
    {
        if (managedBlock is null) return withoutManaged;
        var normalized = withoutManaged.Replace("\r\n", "\n");
        var lines = normalized.Split('\n').ToList();
        // Insert before the first `Host *` catch-all when present, otherwise append.
        var insertAt = lines.FindIndex(l =>
        {
            var trimmed = l.Trim();
            if (!trimmed.StartsWith("Host ", StringComparison.OrdinalIgnoreCase) && !trimmed.StartsWith("Host\t", StringComparison.OrdinalIgnoreCase)) return false;
            var rest = trimmed[4..].Trim();
            return rest is "*" || rest.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries).Contains("*");
        });
        if (insertAt >= 0)
        {
            lines.Insert(insertAt, managedBlock.TrimEnd('\n'));
            lines.Insert(insertAt + 1, string.Empty);
        }
        else
        {
            if (normalized.Length > 0 && !normalized.EndsWith("\n\n", StringComparison.Ordinal))
                lines.Add(string.Empty);
            lines.Add(managedBlock.TrimEnd('\n'));
        }
        var result = string.Join('\n', lines);
        if (!result.EndsWith('\n')) result += "\n";
        return result;
    }

    private Dictionary<string, SyncMapping> LoadMapping()
    {
        var bytes = _store.GetLocal(AliasMapKey);
        if (bytes is null || bytes.Length == 0) return new Dictionary<string, SyncMapping>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var raw = JsonSerializer.Deserialize<Dictionary<string, MappingDto>>(bytes);
            var result = new Dictionary<string, SyncMapping>(StringComparer.OrdinalIgnoreCase);
            if (raw is not null)
            {
                foreach (var (alias, value) in raw)
                {
                    if (!string.IsNullOrEmpty(value.HostId))
                        result[alias] = new SyncMapping(value.HostId, value.Managed);
                }
            }
            return result;
        }
        catch (Exception)
        {
            return new Dictionary<string, SyncMapping>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private sealed class MappingDto
    {
        public string HostId { get; set; } = string.Empty;
        public bool Managed { get; set; }
    }

    private void SaveMapping(Dictionary<string, SyncMapping> mapping)
    {
        var raw = mapping.ToDictionary(kv => kv.Key, kv => new MappingDto
        {
            HostId = kv.Value.HostId,
            Managed = kv.Value.Managed,
        });
        var bytes = JsonSerializer.SerializeToUtf8Bytes(raw);
        var change = new Change { Writer = "sshconfig-sync" };
        change.Local[AliasMapKey] = bytes;
        _store.Commit(change);
    }
}
