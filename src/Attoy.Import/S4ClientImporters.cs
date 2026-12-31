using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Attoy.Core.Hosts;
using Attoy.Core.I18n;

namespace Attoy.Import;

internal static class S4ImportUtil
{
    public static ImportedHostEntry? EntryFromValues(string source, string label, string host, string port, string user,
        string protocol = "SSH", string group = "", string notes = "", string? password = null)
    {
        host = host.Trim();
        if (host.Length == 0) return null;
        var at = host.LastIndexOf('@');
        if (at > 0 && user.Length == 0) { user = host[..at]; host = host[(at + 1)..]; }
        var kind = protocol.Trim().ToUpperInvariant() switch
        {
            "TELNET" => HostProtocol.Telnet,
            "VNC" or "RFB" => HostProtocol.Vnc,
            "RDP" => HostProtocol.Rdp,
            _ => HostProtocol.Ssh,
        };
        return new ImportedHostEntry(new Host
        {
            Label = ImportUtil.Clean(string.IsNullOrWhiteSpace(label) ? host : label, HostValidator.MaxLabelLength),
            Protocol = kind,
            Address = ImportUtil.Clean(host, HostValidator.MaxAddressLength),
            Port = ImportUtil.ParsePort(port, HostDefaults.DefaultPort(kind)),
            User = ImportUtil.Clean(user, 128),
            Group = ImportUtil.Clean(group.Replace('\\', '/'), HostValidator.MaxGroupLength),
            Notes = ImportUtil.Clean(notes, HostValidator.MaxNotesLength),
        }, source, PasswordCandidate: password);
    }

    public static List<(string Key, string Value)> ParseKeyValues(string text)
    {
        var result = new List<(string, string)>();
        foreach (var raw in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith(';') || line.StartsWith('[')) continue;
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var key = line[..eq].Trim().Trim('"', '\'');
            var value = line[(eq + 1)..].Trim().Trim('"', '\'');
            result.Add((key, value));
        }
        return result;
    }
}

public sealed class SecureCrtImporter : IHostImporter
{
    public string Id => "securecrt";
    public string DisplayName => "SecureCRT";
    public HostImportParseResult Parse(string path)
    {
        var entries = new List<ImportedHostEntry>();
        var warnings = new List<string>();
        var files = ImportUtil.EnumerateFiles(path, ".ini", ".session").ToList();
        if (File.Exists(path)) files = [new FileInfo(path)];
        foreach (var file in files)
        {
            var values = S4ImportUtil.ParseKeyValues(ImportUtil.ReadAllText(file.FullName));
            string Get(params string[] names)
            {
                foreach (var (key, value) in values)
                    if (names.Any(n => key.Equals(n, StringComparison.OrdinalIgnoreCase))) return value;
                return string.Empty;
            }
            var host = Get("Hostname", "Host", "HostName");
            if (host.Length == 0) continue;
            var protocol = Get("Protocol Name", "Protocol");
            if (protocol.Length > 0 && protocol is not ("SSH2" or "SSH1" or "SSH" or "Telnet"))
            {
                warnings.Add(Localization.FormatCurrent("i18n.import.securecrt.unsupported_protocol", file.Name, protocol));
                continue;
            }
            var entry = S4ImportUtil.EntryFromValues(file.Name, Get("SessionName", "Name"),
                host, Get("Port", "PortNumber"), Get("Username", "User", "UserName"), protocol, "", "Imported from SecureCRT");
            if (entry is not null) entries.Add(entry);
        }
        return new HostImportParseResult(entries, warnings);
    }
}

public sealed class FinalShellImporter : IHostImporter
{
    public string Id => "finalshell";
    public string DisplayName => "FinalShell";
    public HostImportParseResult Parse(string path)
    {
        var entries = new List<ImportedHostEntry>();
        var warnings = new List<string>();
        foreach (var file in ImportUtil.EnumerateFiles(path, ".json").Where(f => f.Name.Contains("config", StringComparison.OrdinalIgnoreCase) || f.Name.Contains("conn", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                using var doc = JsonDocument.Parse(ImportUtil.ReadAllText(file.FullName), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                var root = doc.RootElement;
                JsonElement array = default;
                if (root.ValueKind == JsonValueKind.Array) array = root;
                else if (root.ValueKind == JsonValueKind.Object)
                {
                    foreach (var name in new[] { "ssh", "hosts", "servers", "list", "connections" })
                        if (root.TryGetProperty(name, out var candidate) && candidate.ValueKind == JsonValueKind.Array) { array = candidate; break; }
                    if (array.ValueKind != JsonValueKind.Array)
                        array = root.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Object && (p.Value.TryGetProperty("host", out _) || p.Value.TryGetProperty("hostname", out _))).Select(p => p.Value).ToArray() is { Length: > 0 } found ? JsonSerializer.SerializeToElement(found) : default;
                }
                if (array.ValueKind != JsonValueKind.Array) continue;
                foreach (var item in array.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    var host = JsonString(item, "host", "hostname", "ip", "address");
                    if (host.Length == 0) continue;
                    var entry = S4ImportUtil.EntryFromValues(file.Name, JsonString(item, "name", "label", "title"), host,
                        JsonString(item, "port"), JsonString(item, "user", "username"),
                        JsonString(item, "protocol", "type") is { Length: > 0 } p ? p : "SSH", JsonString(item, "group", "folder"), "Imported from FinalShell");
                    if (entry is not null) entries.Add(entry);
                }
            }
            catch (JsonException ex) { warnings.Add(Localization.FormatCurrent("i18n.import.common.json_parse_failed", file.Name, ex.Message)); }
        }
        return new HostImportParseResult(entries, warnings);
    }

    private static string JsonString(JsonElement obj, params string[] names)
    {
        foreach (var name in names)
            if (obj.TryGetProperty(name, out var value))
                return value.ValueKind switch { JsonValueKind.String => value.GetString() ?? string.Empty, JsonValueKind.Number => value.ToString(), _ => string.Empty };
        return string.Empty;
    }
}

public sealed class XterminalImporter : IHostImporter
{
    public string Id => "xterminal";
    public string DisplayName => "Xterminal";
    public HostImportParseResult Parse(string path) => JsonHostCollectionImporter.Parse(path, "Xterminal", "Imported from Xterminal");
}

public sealed class XpipeImporter : IHostImporter
{
    public string Id => "xpipe";
    public string DisplayName => "XPipe";
    public HostImportParseResult Parse(string path)
    {
        if (File.Exists(path) && Path.GetExtension(path).Equals(".yml", StringComparison.OrdinalIgnoreCase) ||
            File.Exists(path) && Path.GetExtension(path).Equals(".yaml", StringComparison.OrdinalIgnoreCase))
            return ParseYaml(ImportUtil.ReadAllText(path), Path.GetFileName(path));
        var entries = new List<ImportedHostEntry>();
        var warnings = new List<string>();
        foreach (var file in ImportUtil.EnumerateFiles(path, ".yml", ".yaml", ".json"))
        {
            try
            {
                if (file.Extension.Equals(".json", StringComparison.OrdinalIgnoreCase))
                {
                    var parsed = JsonHostCollectionImporter.Parse(file.FullName, "XPipe", "Imported from XPipe");
                    entries.AddRange(parsed.Entries);
                    warnings.AddRange(parsed.Warnings);
                }
                else
                {
                    var parsed = ParseYaml(ImportUtil.ReadAllText(file.FullName), file.Name);
                    entries.AddRange(parsed.Entries);
                    warnings.AddRange(parsed.Warnings);
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException) { warnings.Add($"{file.Name}: {ex.Message}"); }
        }
        return new HostImportParseResult(entries, warnings);
    }

    private static HostImportParseResult ParseYaml(string text, string source)
    {
        var entries = new List<ImportedHostEntry>();
        var current = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void Flush()
        {
            if (current.TryGetValue("host", out var host) || current.TryGetValue("hostname", out host))
            {
                current.TryGetValue("name", out var name); current.TryGetValue("user", out var user); current.TryGetValue("port", out var port);
                current.TryGetValue("group", out var group);
                var entry = S4ImportUtil.EntryFromValues(source, name ?? string.Empty, host ?? string.Empty, port ?? string.Empty,
                    user ?? string.Empty, "SSH", group ?? string.Empty, "Imported from XPipe");
                if (entry is not null) entries.Add(entry);
            }
            current.Clear();
        }
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("- ") || line == "---")
            {
                Flush();
                if (line.Length > 2)
                {
                    var pair = line[2..].Split(':', 2);
                    if (pair.Length == 2) current[pair[0].Trim()] = pair[1].Trim().Trim('"', '\'');
                }
                continue;
            }
            var colon = line.IndexOf(':');
            if (colon > 0 && !line.StartsWith('#'))
            {
                var key = line[..colon].Trim().TrimStart('-').Trim().ToLowerInvariant();
                if (key is "host" or "hostname" or "name" or "user" or "username" or "port" or "group")
                    current[key == "username" ? "user" : key] = line[(colon + 1)..].Trim().Trim('"', '\'');
            }
        }
        Flush();
        return new HostImportParseResult(entries, []);
    }
}

public sealed class UniTermImporter : IHostImporter, IUnlockableHostImporter
{
    public string Id => "uniterm";
    public string DisplayName => "UniTerm";

    public bool RequiresPassword(string path)
    {
        var file = ResolveFile(path);
        if (file is null) return false;
        try
        {
            using var doc = JsonDocument.Parse(ImportUtil.ReadAllText(file.FullName), Lenient);
            return doc.RootElement.ValueKind == JsonValueKind.Object &&
                   doc.RootElement.TryGetProperty("encrypted", out var encrypted) && encrypted.ValueKind == JsonValueKind.True;
        }
        catch (Exception) { return false; }
    }

    public HostImportParseResult Parse(string path) => ParseInternal(path, null);

    public HostImportParseResult ParseWithPassword(string path, string masterPassword)
    {
        ArgumentNullException.ThrowIfNull(masterPassword);
        if (masterPassword.Length == 0) throw new InvalidDataException(Localization.TCurrent("i18n.import.uniterm.password_required"));
        return ParseInternal(path, masterPassword);
    }

    private static readonly JsonDocumentOptions Lenient = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    private static FileInfo? ResolveFile(string path)
    {
        if (File.Exists(path)) return new FileInfo(path);
        return ImportUtil.EnumerateFiles(path, ".utm", ".json").FirstOrDefault();
    }

    private static HostImportParseResult ParseInternal(string path, string? password)
    {
        var warnings = new List<string>();
        var entries = new List<ImportedHostEntry>();
        var skipped = 0;
        var file = ResolveFile(path);
        if (file is null) return new HostImportParseResult([], [Localization.TCurrent("i18n.import.uniterm.file_not_found")], 1);
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(ImportUtil.ReadAllText(file.FullName), Lenient);
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            return new HostImportParseResult([], [Localization.FormatCurrent("i18n.import.uniterm.parse_failed", ex.Message)], 1);
        }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("format", out var format) || format.ValueKind != JsonValueKind.String ||
                !string.Equals(format.GetString(), "uniterm", StringComparison.OrdinalIgnoreCase))
            {
                if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("encrypted", out var legacyEnc) && legacyEnc.ValueKind == JsonValueKind.True)
                    return new HostImportParseResult([], [Localization.TCurrent("i18n.import.uniterm.encrypted_without_format")], 1);
                return new HostImportParseResult([], [Localization.TCurrent("i18n.import.uniterm.invalid_format")], 1);
            }
            var encrypted = root.TryGetProperty("encrypted", out var enc) && enc.ValueKind == JsonValueKind.True;
            byte[]? key = null;
            if (encrypted)
            {
                if (password is null)
                {
                    warnings.Add(Localization.TCurrent("i18n.import.uniterm.encrypted_warning"));
                }
                else
                {
                    key = DeriveKey(root, password);
                }
            }
            var groups = ParseGroups(root);
            var plaintextSecrets = 0;
            if (root.TryGetProperty("connections", out var connections) && connections.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in connections.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) { skipped++; continue; }
                    var kind = JsonString(item, "type").Trim().ToLowerInvariant() switch
                    {
                        "ssh" or "sftp" => HostProtocol.Ssh,
                        "rdp" => HostProtocol.Rdp,
                        "vnc" => HostProtocol.Vnc,
                        "telnet" => HostProtocol.Telnet,
                        _ => (HostProtocol?)null,
                    };
                    if (kind is null) { skipped++; continue; }
                    var host = JsonString(item, "host").Trim();
                    if (host.Length == 0) { skipped++; continue; }
                    var protocol = JsonString(item, "protocol", "type");
                    var authType = JsonString(item, "authType").Trim();
                    var rawPassword = JsonString(item, "password");
                    string passwordCandidate = string.Empty;
                    if (encrypted && password is null)
                    {
                        passwordCandidate = string.Empty;
                    }
                    else if (encrypted)
                    {
                        if (!UniTermCrypto.TryDecryptField(rawPassword, key!, out var decrypted) ||
                            !UniTermCrypto.TryDecryptField(JsonString(item, "keyContent"), key!, out _) ||
                            !UniTermCrypto.TryDecryptField(JsonString(item, "totpSecret"), key!, out _))
                            throw new InvalidDataException(Localization.TCurrent("i18n.import.uniterm.bad_password_or_corrupt"));
                        passwordCandidate = decrypted;
                    }
                    else
                    {
                        if (rawPassword.StartsWith(UniTermCrypto.Prefix, StringComparison.Ordinal))
                            warnings.Add(Localization.FormatCurrent("i18n.import.uniterm.unmarked_encrypted_field", file.Name));
                        else
                            passwordCandidate = rawPassword;
                    }
                    if (kind == HostProtocol.Ssh && (authType.Equals("key", StringComparison.OrdinalIgnoreCase) ||
                                                     authType.Equals("keyText", StringComparison.OrdinalIgnoreCase) ||
                                                     authType.Equals("publicKey", StringComparison.OrdinalIgnoreCase)))
                        passwordCandidate = string.Empty;
                    if (kind == HostProtocol.Telnet) passwordCandidate = string.Empty;
                    if (!string.IsNullOrEmpty(passwordCandidate) && !encrypted) plaintextSecrets++;
                    var user = JsonString(item, "user");
                    if (kind == HostProtocol.Rdp)
                    {
                        var domain = JsonString(item, "rdpDomain").Trim();
                        if (domain.Length > 0 && user.Length > 0 && !user.Contains('\\')) user = domain + "\\" + user;
                    }
                    var group = ResolveGroup(groups, JsonString(item, "groupId"));
                    var entry = S4ImportUtil.EntryFromValues(file.Name, JsonString(item, "name"), host,
                        JsonString(item, "port"), user, protocol, group, "Imported from UniTerm",
                        string.IsNullOrEmpty(passwordCandidate) ? null : passwordCandidate);
                    if (entry is null) { skipped++; continue; }
                    var keyPath = JsonString(item, "keyPath").Trim();
                    if (keyPath.Length > 0)
                        entry = entry with { Host = entry.Host with { IdentityFile = ImportUtil.Clean(keyPath, 4096) } };
                    var notes = JsonString(item, "remark");
                    if (notes.Length > 0)
                        entry = entry with { Host = entry.Host with { Notes = ImportUtil.Clean(notes, HostValidator.MaxNotesLength) } };
                    entries.Add(entry);
                }
            }
            if (plaintextSecrets > 0)
                warnings.Add(Localization.FormatCurrent("i18n.import.common.plaintext_passwords_confirm", file.Name, plaintextSecrets));
            if (key is not null) Array.Clear(key);
        }
        return new HostImportParseResult(entries, warnings, skipped);
    }

    private static byte[] DeriveKey(JsonElement root, string password)
    {
        if (!root.TryGetProperty("kdf", out var kdf) || kdf.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException(Localization.TCurrent("i18n.import.uniterm.missing_crypto_params"));
        var algo = JsonString(kdf, "algo");
        if (!string.Equals(algo, "pbkdf2-sha256", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(Localization.TCurrent("i18n.import.uniterm.unsupported_crypto_params"));
        if (!kdf.TryGetProperty("iterations", out var iter) || !iter.TryGetInt32(out var iterations) ||
            iterations <= 0 || iterations > UniTermCrypto.MaxIterations)
            throw new InvalidDataException(Localization.TCurrent("i18n.import.uniterm.invalid_crypto_params"));
        byte[] salt;
        try { salt = Convert.FromBase64String(JsonString(kdf, "salt")); }
        catch (FormatException) { throw new InvalidDataException(Localization.TCurrent("i18n.import.uniterm.invalid_crypto_params")); }
        if (salt.Length is 0 or > 1024) throw new InvalidDataException(Localization.TCurrent("i18n.import.uniterm.invalid_crypto_params"));
        return UniTermCrypto.DeriveKey(password, salt, iterations);
    }

    private static Dictionary<string, (string Name, string? ParentId)> ParseGroups(JsonElement root)
    {
        var result = new Dictionary<string, (string, string?)>(StringComparer.Ordinal);
        if (!root.TryGetProperty("groups", out var groups) || groups.ValueKind != JsonValueKind.Array) return result;
        foreach (var group in groups.EnumerateArray())
        {
            if (group.ValueKind != JsonValueKind.Object) continue;
            var id = JsonString(group, "id");
            if (id.Length == 0 || result.ContainsKey(id)) continue;
            string? parent = group.TryGetProperty("parentId", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
            result[id] = (JsonString(group, "name"), parent);
        }
        return result;
    }

    private static string ResolveGroup(Dictionary<string, (string Name, string? ParentId)> groups, string groupId)
    {
        if (string.IsNullOrWhiteSpace(groupId) || !groups.ContainsKey(groupId)) return string.Empty;
        var names = new List<string>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var current = (string?)groupId;
        while (current is not null && visited.Add(current) && groups.TryGetValue(current, out var group))
        {
            var name = ImportUtil.Clean(group.Name, 256);
            if (name.Length > 0) names.Add(name);
            current = group.ParentId;
        }
        names.Reverse();
        if (names.Count > 32) names = names.Skip(names.Count - 32).ToList();
        return string.Join('/', names);
    }

    private static string JsonString(JsonElement obj, params string[] names)
    {
        foreach (var name in names)
            if (obj.TryGetProperty(name, out var value))
                return value.ValueKind switch
                {
                    JsonValueKind.String => value.GetString() ?? string.Empty,
                    JsonValueKind.Number => value.ToString(),
                    _ => string.Empty,
                };
        return string.Empty;
    }
}

public sealed class NetcattyImporter : IHostImporter
{
    public string Id => "netcatty";
    public string DisplayName => "Netcatty";
    public HostImportParseResult Parse(string path)
    {
        var warnings = new List<string>();
        var entries = new List<ImportedHostEntry>();
        var skipped = 0;
        var files = ImportUtil.EnumerateFiles(path, ".csv").ToList();
        if (File.Exists(path)) files = [new FileInfo(path)];
        if (File.Exists(path) && Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase))
        {
            return JsonHostCollectionImporter.ParseText(ImportUtil.ReadAllText(path), Path.GetFileName(path), "Netcatty", "Imported from Netcatty", inspectPasswords: true, warnings);
        }
        if (files.Count == 0) return new HostImportParseResult([], [Localization.TCurrent("i18n.import.netcatty.file_not_found")], 1);
        foreach (var file in files)
        {
            try
            {
                var rows = ParseCsv(ImportUtil.ReadAllText(file.FullName));
                if (rows.Count == 0) { warnings.Add(Localization.FormatCurrent("i18n.import.common.file_empty", file.Name)); skipped++; continue; }
                var header = rows[0].Select(cell => cell.Trim().TrimStart('\uFEFF').ToLowerInvariant()).ToList();
                int Column(params string[] names)
                {
                    foreach (var name in names)
                    {
                        var index = header.IndexOf(name);
                        if (index >= 0) return index;
                    }
                    return -1;
                }
                var cGroup = Column("groups", "group");
                var cLabel = Column("label", "name");
                var cHost = Column("hostname/ip", "hostname", "host");
                var cProtocol = Column("protocol");
                var cPort = Column("port");
                var cUser = Column("username", "user");
                var cPassword = Column("password");
                var cKey = Column("keypath");
                if (cHost < 0)
                {
                    warnings.Add(Localization.FormatCurrent("i18n.import.netcatty.invalid_csv", file.Name));
                    skipped++;
                    continue;
                }
                var plaintextCount = 0;
                for (var rowIndex = 1; rowIndex < rows.Count; rowIndex++)
                {
                    var row = rows[rowIndex];
                    string Cell(int index) => index >= 0 && index < row.Count ? row[index] : string.Empty;
                    var host = Cell(cHost).Trim().Trim('[', ']');
                    if (host.Length == 0) continue;
                    var protocol = Cell(cProtocol).Trim().ToLowerInvariant();
                    var kind = protocol switch
                    {
                        "" or "ssh" or "ssh2" or "ssh-2" => HostProtocol.Ssh,
                        "telnet" => HostProtocol.Telnet,
                        _ => (HostProtocol?)null,
                    };
                    if (kind is null) { skipped++; continue; }
                    var user = NetcattyText(Cell(cUser));
                    if (kind == HostProtocol.Telnet) user = string.Empty;
                    var group = string.Join('/', NetcattyText(Cell(cGroup)).Split('/', StringSplitOptions.RemoveEmptyEntries)
                        .Select(part => ImportUtil.Clean(part, 256)).Where(part => part.Length > 0).TakeLast(32));
                    var password = string.Empty;
                    if (kind == HostProtocol.Ssh && string.IsNullOrWhiteSpace(Cell(cKey)))
                        password = NetcattyText(Cell(cPassword));
                    if (kind == HostProtocol.Ssh && !string.IsNullOrWhiteSpace(Cell(cPassword))) plaintextCount++;
                    var entry = S4ImportUtil.EntryFromValues($"{file.Name}: line {rowIndex + 1}", NetcattyText(Cell(cLabel)), host,
                        Cell(cPort).Trim(), user, kind == HostProtocol.Telnet ? "TELNET" : "SSH", group,
                        "Imported from Netcatty", string.IsNullOrEmpty(password) ? null : password);
                    if (entry is null) { skipped++; continue; }
                    entries.Add(entry);
                }
                if (plaintextCount > 0)
                    warnings.Add(Localization.FormatCurrent("i18n.import.common.plaintext_passwords_confirm", file.Name, plaintextCount));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                warnings.Add(Localization.FormatCurrent("i18n.import.common.read_failed", file.Name, ex.Message));
                skipped++;
            }
        }
        return new HostImportParseResult(entries, warnings, skipped);
    }

    private static string NetcattyText(string value) =>
        value.Length > 1 && value[0] == '\'' && "=+-@\t\r".Contains(value[1]) ? value[1..] : value;

    private static List<List<string>> ParseCsv(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var cell = new StringBuilder();
        var inQuotes = false;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                    else inQuotes = false;
                }
                else cell.Append(ch);
                continue;
            }
            if (ch == '"') { inQuotes = true; continue; }
            if (ch == ',') { row.Add(cell.ToString()); cell.Clear(); continue; }
            if (ch is '\r' or '\n')
            {
                if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                row.Add(cell.ToString());
                cell.Clear();
                if (row.Count > 1 || row[0].Length > 0) rows.Add(row);
                row = [];
                continue;
            }
            cell.Append(ch);
        }
        if (cell.Length > 0 || row.Count > 0)
        {
            row.Add(cell.ToString());
            if (row.Count > 1 || row[0].Length > 0) rows.Add(row);
        }
        return rows;
    }
}

public sealed class RemoteDesktopManagerImporter : IHostImporter
{
    public string Id => "rdm";
    public string DisplayName => "Remote Desktop Manager";
    public HostImportParseResult Parse(string path)
    {
        var entries = new List<ImportedHostEntry>();
        var warnings = new List<string>();
        var files = ImportUtil.EnumerateFiles(path, ".xml", ".json", ".rdm").ToList();
        if (File.Exists(path)) files = [new FileInfo(path)];
        foreach (var file in files)
        {
            var text = ImportUtil.ReadAllText(file.FullName);
            if (text.TrimStart().StartsWith('{') || text.TrimStart().StartsWith('['))
            {
                try
                {
                    var parsed = JsonHostCollectionImporter.ParseText(text, file.Name, "Remote Desktop Manager", "Imported from Remote Desktop Manager");
                    entries.AddRange(parsed.Entries); warnings.AddRange(parsed.Warnings);
                }
                catch (JsonException ex) { warnings.Add($"{file.Name}: {ex.Message}"); }
                continue;
            }
            try
            {
                var doc = XDocument.Parse(text, LoadOptions.None);
                foreach (var element in doc.Descendants())
                {
                    var host = element.Attribute("Host")?.Value ?? element.Attribute("Hostname")?.Value ?? element.Element("Host")?.Value
                        ?? element.Attribute("ConnectionType")?.Value;
                    if (string.IsNullOrWhiteSpace(host)) continue;
                    var hostName = element.Attribute("Hostname")?.Value ?? element.Attribute("Host")?.Value ?? element.Element("Host")?.Value ?? host;
                    if (hostName.Contains("://", StringComparison.Ordinal)) continue;
                    var protocol = element.Attribute("ConnectionType")?.Value ?? element.Attribute("Type")?.Value ?? "SSH";
                    var enabled = element.Attribute("ConnectionType")?.Value ?? "SSH";
                    var entry = S4ImportUtil.EntryFromValues(file.Name, element.Attribute("Name")?.Value ?? "",
                        hostName, element.Attribute("Port")?.Value ?? "", element.Attribute("Username")?.Value ?? "",
                        protocol, element.Attribute("Group")?.Value ?? "", "Imported from Remote Desktop Manager");
                    if (entry is not null) entries.Add(entry);
                }
            }
            catch (Exception ex) when (ex is System.Xml.XmlException or InvalidOperationException) { warnings.Add(Localization.FormatCurrent("i18n.import.common.xml_parse_failed", file.Name, ex.Message)); }
        }
        return new HostImportParseResult(entries, warnings);
    }
}

public sealed class MRemoteNgImporter : IHostImporter
{
    public string Id => "mremoteng";
    public string DisplayName => "mRemoteNG";
    public HostImportParseResult Parse(string path)
    {
        var entries = new List<ImportedHostEntry>();
        var warnings = new List<string>();
        foreach (var file in ImportUtil.EnumerateFiles(path, ".xml").ToList())
        {
            try
            {
                var doc = XDocument.Parse(ImportUtil.ReadAllText(file.FullName), LoadOptions.None);
                foreach (var node in doc.Descendants().Where(e => e.Name.LocalName.Equals("Node", StringComparison.OrdinalIgnoreCase)))
                {
                    var hostname = node.Attribute("Hostname")?.Value ?? string.Empty;
                    if (hostname.Length == 0) continue;
                    var protocol = node.Attribute("Protocol")?.Value ?? "SSH2";
                    if (protocol.StartsWith("RDP", StringComparison.OrdinalIgnoreCase) || protocol.StartsWith("VNC", StringComparison.OrdinalIgnoreCase))
                    {
                        warnings.Add(Localization.FormatCurrent("i18n.import.mremoteng.skipped_desktop_node", file.Name, node.Attribute("Name")?.Value, protocol));
                        continue;
                    }
                    var entry = S4ImportUtil.EntryFromValues(file.Name, node.Attribute("Name")?.Value ?? "", hostname,
                        node.Attribute("Port")?.Value ?? "", node.Attribute("Username")?.Value ?? "", protocol,
                        "", "Imported from mRemoteNG");
                    if (entry is not null) entries.Add(entry);
                }
            }
            catch (Exception ex) when (ex is System.Xml.XmlException or InvalidOperationException) { warnings.Add(Localization.FormatCurrent("i18n.import.common.xml_parse_failed", file.Name, ex.Message)); }
        }
        return new HostImportParseResult(entries, warnings);
    }
}

internal static class JsonHostCollectionImporter
{
    public static HostImportParseResult Parse(string path, string label, string note) => Parse(path, label, note, false, []);
    public static HostImportParseResult Parse(string path, string label, string note, bool inspectPasswords, List<string> warnings)
    {
        var files = ImportUtil.EnumerateFiles(path, ".json").ToList();
        if (File.Exists(path)) files = [new FileInfo(path)];
        var entries = new List<ImportedHostEntry>();
        var skipped = 0;
        foreach (var file in files)
        {
            try
            {
                var parsed = ParseText(ImportUtil.ReadAllText(file.FullName), file.Name, label, note, inspectPasswords, warnings);
                entries.AddRange(parsed.Entries);
                warnings.AddRange(parsed.Warnings);
                skipped += parsed.Skipped;
            }
            catch (JsonException ex) { warnings.Add(Localization.FormatCurrent("i18n.import.common.json_parse_failed", file.Name, ex.Message)); skipped++; }
        }
        return new HostImportParseResult(entries, warnings, skipped);
    }

    public static HostImportParseResult ParseText(string text, string source, string label, string note,
        bool inspectPasswords = false, List<string>? warnings = null)
    {
        warnings ??= [];
        var entries = new List<ImportedHostEntry>();
        var skipped = 0;
        using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        IEnumerable<JsonElement> items = doc.RootElement.ValueKind switch
        {
            JsonValueKind.Array => doc.RootElement.EnumerateArray().ToList(),
            JsonValueKind.Object when doc.RootElement.TryGetProperty("hosts", out var hosts) && hosts.ValueKind == JsonValueKind.Array => hosts.EnumerateArray().ToList(),
            JsonValueKind.Object when doc.RootElement.TryGetProperty("connections", out var connections) && connections.ValueKind == JsonValueKind.Array => connections.EnumerateArray().ToList(),
            JsonValueKind.Object => doc.RootElement.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Object).Select(p => p.Value).ToList(),
            _ => [],
        };
        var plaintextPasswords = 0;
        foreach (var item in items)
        {
            if (item.ValueKind != JsonValueKind.Object) { skipped++; continue; }
            var host = JsonString(item, "host", "hostname", "address", "ip", "server");
            if (host.Length == 0) { skipped++; continue; }
            var password = JsonString(item, "password", "pass", "pwd");
            if (inspectPasswords && password.Length > 0) plaintextPasswords++;
            var entry = S4ImportUtil.EntryFromValues(source, JsonString(item, "name", "label", "title"), host,
                JsonString(item, "port"), JsonString(item, "user", "username", "login"),
                JsonString(item, "protocol", "type") is { Length: > 0 } p ? p : "SSH",
                JsonString(item, "group", "folder", "category"), note,
                inspectPasswords && password.Length > 0 ? password : null);
            if (entry is null) { skipped++; continue; }
            entries.Add(entry);
        }
        if (plaintextPasswords > 0)
            warnings.Add(Localization.FormatCurrent("i18n.import.common.plaintext_passwords_candidates", source, plaintextPasswords));
        return new HostImportParseResult(entries, warnings, skipped);
    }

    private static string JsonString(JsonElement obj, params string[] names)
    {
        foreach (var name in names)
            if (obj.TryGetProperty(name, out var value))
                return value.ValueKind switch { JsonValueKind.String => value.GetString() ?? string.Empty, JsonValueKind.Number => value.ToString(), _ => string.Empty };
        return string.Empty;
    }
}
