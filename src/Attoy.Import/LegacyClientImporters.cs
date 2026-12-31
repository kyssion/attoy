using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Attoy.Core.Hosts;
using Attoy.Core.I18n;

namespace Attoy.Import;

public sealed class PuTTYImporter : IHostImporter
{
    public string Id => "putty";
    public string DisplayName => "PuTTY";

    public HostImportParseResult Parse(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("PuTTY file not found", path);
        var text = ImportUtil.ReadAllText(path);
        var entries = new List<ImportedHostEntry>();
        var warnings = new List<string>();
        if (text.TrimStart().StartsWith("Windows Registry Editor", StringComparison.OrdinalIgnoreCase) || text.Contains("[HKEY_", StringComparison.OrdinalIgnoreCase))
        {
            ParseRegistry(text, Path.GetFileName(path), entries, warnings);
        }
        else
        {
            var values = ParseSessionIni(text);
            var name = Path.GetFileName(path);
            AddPuTTYSession(name, values, Path.GetFileName(path), entries, warnings);
        }
        return new HostImportParseResult(entries, warnings);
    }

    private static void ParseRegistry(string text, string source, List<ImportedHostEntry> entries, List<string> warnings)
    {
        const string marker = @"\software\simontatham\putty\sessions\";
        string? name = null;
        Dictionary<string, string>? values = null;
        void Flush()
        {
            if (name is not null && values is not null) AddPuTTYSession(name, values, source, entries, warnings);
            name = null; values = null;
        }
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                Flush();
                var key = line[1..^1];
                var idx = key.ToLowerInvariant().IndexOf(marker, StringComparison.Ordinal);
                if (idx >= 0)
                {
                    var rawName = key[(idx + marker.Length)..];
                    if (rawName.Length > 0 && !rawName.Contains('\\'))
                    {
                        name = Uri.UnescapeDataString(rawName);
                        values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    }
                }
                continue;
            }
            if (values is null || !line.StartsWith('"')) continue;
            var eq = line.IndexOf('"', 1);
            if (eq < 0) continue;
            var keyName = line[1..eq];
            var rest = line[(eq + 1)..].TrimStart();
            if (!rest.StartsWith('=')) continue;
            rest = rest[1..].TrimStart();
            if (rest.StartsWith("dword:", StringComparison.OrdinalIgnoreCase))
            {
                if (long.TryParse(rest[6..], System.Globalization.NumberStyles.HexNumber, null, out var number))
                    values[keyName] = number.ToString();
            }
            else if (rest.Length >= 2 && rest[0] == '"' && rest[^1] == '"')
            {
                values[keyName] = rest[1..^1].Replace("\\\"", "\"").Replace("\\\\", "\\");
            }
        }
        Flush();
    }

    private static Dictionary<string, string> ParseSessionIni(string text)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Trim();
            var eq = line.IndexOf('=');
            if (eq > 0) values[line[..eq].Trim()] = line[(eq + 1)..].Trim();
        }
        return values;
    }

    private static void AddPuTTYSession(string name, Dictionary<string, string> values, string source,
        List<ImportedHostEntry> entries, List<string> warnings)
    {
        if (!values.TryGetValue("HostName", out var hostName) || string.IsNullOrWhiteSpace(hostName))
        {
            warnings.Add(Localization.FormatCurrent("i18n.import.putty.missing_hostname", source, name));
            return;
        }
        var host = hostName.Trim();
        var user = values.GetValueOrDefault("UserName") ?? string.Empty;
        var at = host.LastIndexOf('@');
        if (at >= 0)
        {
            user = host[..at];
            host = host[(at + 1)..];
        }
        var protocol = values.GetValueOrDefault("Protocol")?.Trim().ToLowerInvariant();
        var kind = protocol switch
        {
            null or "" or "ssh" or "ssh2" => HostProtocol.Ssh,
            "telnet" => HostProtocol.Telnet,
            _ => HostProtocol.Ssh,
        };
        if (protocol is not (null or "" or "ssh" or "ssh2" or "telnet"))
        {
            warnings.Add(Localization.FormatCurrent("i18n.import.putty.unsupported_protocol", source, protocol, name));
            return;
        }
        entries.Add(new ImportedHostEntry(new Host
        {
            Label = ImportUtil.Clean(name, HostValidator.MaxLabelLength),
            Protocol = kind,
            Address = ImportUtil.Clean(host, HostValidator.MaxAddressLength),
            Port = ImportUtil.ParsePort(values.GetValueOrDefault("PortNumber"), HostDefaults.DefaultPort(kind)),
            User = ImportUtil.Clean(user, 128),
            IdentityFile = ImportUtil.NullIfEmpty(ImportUtil.ExpandHome(values.GetValueOrDefault("PublicKeyFile"))),
            ProxyCommand = ImportUtil.NullIfEmpty(values.GetValueOrDefault("ProxyCommand")),
            Notes = "Imported from PuTTY",
        }, source));
    }
}

public sealed class XshellImporter : IHostImporter
{
    public string Id => "xshell";
    public string DisplayName => "Xshell";

    public HostImportParseResult Parse(string path)
    {
        var entries = new List<ImportedHostEntry>();
        var warnings = new List<string>();
        foreach (var file in ImportUtil.EnumerateFiles(path, ".xsh", ".xts"))
        {
            if (file.Extension.Equals(".xts", StringComparison.OrdinalIgnoreCase))
            {
                if (!TryParseXts(file, entries, warnings)) continue;
                continue;
            }
            ParseXshFile(file, path, entries, warnings, ImportUtil.ReadAllText(file.FullName), file.Directory!);
        }
        return new HostImportParseResult(entries, warnings);
    }

    private static bool TryParseXts(FileInfo file, List<ImportedHostEntry> entries, List<string> warnings)
    {
        try
        {
            using var archive = System.IO.Compression.ZipFile.OpenRead(file.FullName);
            var count = 0;
            foreach (var entry in archive.Entries.Where(e => e.Name.EndsWith(".xsh", StringComparison.OrdinalIgnoreCase)))
            {
                if (entry.Length > 1024 * 1024) { warnings.Add(Localization.FormatCurrent("i18n.import.xshell.oversized_entry", file.Name, entry.FullName)); continue; }
                using var reader = new StreamReader(entry.Open(), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                var text = reader.ReadToEnd();
                ParseXshText(entry.Name, text, entries, warnings);
                count++;
            }
            if (count == 0) warnings.Add(Localization.FormatCurrent("i18n.import.xshell.xts_no_sessions", file.Name));
            return count > 0;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            warnings.Add(Localization.FormatCurrent("i18n.import.xshell.xts_read_failed", file.Name, ex.Message));
            return false;
        }
    }

    private static void ParseXshFile(FileInfo file, string rootPath, List<ImportedHostEntry> entries, List<string> warnings, string text, DirectoryInfo directory)
    {
        var root = File.Exists(rootPath) ? directory : new DirectoryInfo(rootPath);
        var relative = Path.GetRelativePath(root.FullName, directory.FullName);
        var group = relative is "." or "" ? string.Empty : relative.Replace('\\', '/');
        ParseXshText(file.Name, text, entries, warnings, group);
    }

    private static void ParseXshText(string fileName, string text, List<ImportedHostEntry> entries, List<string> warnings, string group = "")
    {
        var sections = ImportUtil.ParseIniValues(text, out var parsed);
        var connection = parsed.FirstOrDefault(s => s.Name.Equals("CONNECTION", StringComparison.OrdinalIgnoreCase)).Values
            ?? new Dictionary<string, string>();
        if (!connection.TryGetValue("Host", out var host) && !connection.ContainsKey("Protocol"))
        {
            warnings.Add(Localization.FormatCurrent("i18n.import.xshell.missing_connection", fileName));
            return;
        }
        var protocol = connection.GetValueOrDefault("Protocol")?.Trim().ToUpperInvariant();
        var kind = protocol switch
        {
            null or "" or "SSH" or "SSH2" => HostProtocol.Ssh,
            "TELNET" => HostProtocol.Telnet,
            _ => HostProtocol.Ssh,
        };
        if (protocol is not (null or "" or "SSH" or "SSH2" or "TELNET"))
        {
            warnings.Add(Localization.FormatCurrent("i18n.import.xshell.unsupported_protocol", fileName, protocol));
            return;
        }
        var auth = parsed.FirstOrDefault(s => s.Name.Equals("CONNECTION:AUTHENTICATION", StringComparison.OrdinalIgnoreCase)).Values
            ?? new Dictionary<string, string>();
        var user = auth.GetValueOrDefault("UserName") ?? string.Empty;
        var key = auth.GetValueOrDefault("UserKey");
        entries.Add(new ImportedHostEntry(new Host
        {
            Label = ImportUtil.Clean(Path.GetFileNameWithoutExtension(fileName), HostValidator.MaxLabelLength),
            Protocol = kind,
            Address = ImportUtil.Clean(host ?? string.Empty, HostValidator.MaxAddressLength),
            Port = ImportUtil.ParsePort(connection.GetValueOrDefault("Port"), HostDefaults.DefaultPort(kind)),
            User = ImportUtil.Clean(kind == HostProtocol.Telnet ? string.Empty : user, 128),
            Group = ImportUtil.Clean(group, HostValidator.MaxGroupLength),
            IdentityFile = IsPlaceholderKey(key) ? null : ImportUtil.NullIfEmpty(ImportUtil.ExpandHome(key)),
            Notes = ImportUtil.Clean(DecodeXshellText(connection.GetValueOrDefault("Description")), HostValidator.MaxNotesLength),
        }, fileName));
    }

    private static bool IsPlaceholderKey(string? key) =>
        string.IsNullOrWhiteSpace(key) || key.StartsWith("fake", StringComparison.OrdinalIgnoreCase) || key.Equals("none", StringComparison.OrdinalIgnoreCase);

    private static string DecodeXshellText(string? value) =>
        value?.Replace("\\n", "\n").Replace("\\r", "\r").Replace("\\t", "\t").Replace("\\\\", "\\") ?? string.Empty;
}

public sealed class MobaXtermImporter : IHostImporter
{
    public string Id => "mobaxterm";
    public string DisplayName => "MobaXterm";

    public HostImportParseResult Parse(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("MobaXterm session file not found", path);
        var bytes = File.ReadAllBytes(path);
        var text = DecodeText(bytes);
        var entries = new List<ImportedHostEntry>();
        var warnings = new List<string>();
        if (path.EndsWith(".ini", StringComparison.OrdinalIgnoreCase) || text.Contains("[Bookmarks", StringComparison.OrdinalIgnoreCase))
        {
            ParseIni(text, Path.GetFileName(path), entries, warnings);
            if (entries.Count == 0 && !text.Contains("[Bookmarks", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("not a MobaXterm sessions file: it has no [Bookmarks] section");
            return new HostImportParseResult(entries, warnings);
        }
        // Plain MobaXterm .mxtsessions lines: Name=#sessionid#0%host%port%user%...
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Trim();
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            AddSession(line[..eq].Trim(), line[(eq + 1)..].Trim(), string.Empty, Path.GetFileName(path), entries, warnings);
        }
        return new HostImportParseResult(entries, warnings);
    }

    private static string DecodeText(byte[] bytes)
    {
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        try { return new UTF8Encoding(false, true).GetString(bytes); }
        catch (DecoderFallbackException)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            try { return Encoding.GetEncoding("GB18030").GetString(bytes); }
            catch (Exception) { return Encoding.Latin1.GetString(bytes); }
        }
    }

    private static void ParseIni(string text, string source, List<ImportedHostEntry> entries, List<string> warnings)
    {
        var sections = ImportUtil.ParseIniValues(text, out var parsed);
        foreach (var section in parsed.Where(s => s.Name.StartsWith("Bookmarks", StringComparison.OrdinalIgnoreCase)))
        {
            var group = (section.Values.GetValueOrDefault("SubRep") ?? string.Empty).Replace('\\', '/').Trim('/');
            foreach (var (key, value) in section.Values)
            {
                if (key.Equals("SubRep", StringComparison.OrdinalIgnoreCase) || key.Equals("ImgNum", StringComparison.OrdinalIgnoreCase)) continue;
                AddSession(key, value, group, source, entries, warnings);
            }
        }
    }

    private static void AddSession(string name, string value, string group, string source,
        List<ImportedHostEntry> entries, List<string> warnings)
    {
        if (!value.StartsWith('#')) return;
        var rest = value[1..];
        var hash = rest.IndexOf('#');
        if (hash < 0) return;
        var fields = rest[(hash + 1)..].Split('%');
        if (fields.Length < 4) return;
        var type = fields[0];
        if (type is not ("0" or "1"))
        {
            warnings.Add(Localization.FormatCurrent("i18n.import.mobaxterm.unsupported_type", source, type, name));
            return;
        }
        var kind = type == "0" ? HostProtocol.Ssh : HostProtocol.Telnet;
        var user = fields[3].Trim();
        if (user.Length >= 2 && user[0] == '[' && user[^1] == ']') user = user[1..^1];
        entries.Add(new ImportedHostEntry(new Host
        {
            Label = ImportUtil.Clean(name, HostValidator.MaxLabelLength),
            Protocol = kind,
            Address = ImportUtil.Clean(fields[1], HostValidator.MaxAddressLength),
            Port = ImportUtil.ParsePort(fields[2], HostDefaults.DefaultPort(kind)),
            User = ImportUtil.Clean(user, 128),
            Group = ImportUtil.Clean(group, HostValidator.MaxGroupLength),
            Notes = "Imported from MobaXterm",
        }, source));
    }
}

public sealed class WinScpImporter : IHostImporter
{
    public string Id => "winscp";
    public string DisplayName => "WinSCP";

    public HostImportParseResult Parse(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("WinSCP ini not found", path);
        var text = ImportUtil.ReadAllText(path);
        var sections = ImportUtil.ParseIniValues(text, out var parsed);
        var entries = new List<ImportedHostEntry>();
        var warnings = new List<string>();
        foreach (var section in parsed)
        {
            var lower = section.Name.ToLowerInvariant();
            if (!lower.StartsWith("sessions\\") && !lower.StartsWith("sessions/") && !lower.Equals("sessions")) continue;
            var pathPart = section.Name.Contains('\\') ? section.Name[(section.Name.IndexOf('\\') + 1)..] : section.Name[(section.Name.IndexOf('/') + 1)..];
            var parts = pathPart.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) continue;
            var name = Uri.UnescapeDataString(parts[^1]);
            var group = string.Join('/', parts[..^1].Select(Uri.UnescapeDataString));
            var values = section.Values;
            if (values.GetValueOrDefault("IsWorkspace") is "1") continue;
            var protocolText = values.GetValueOrDefault("FSProtocol");
            if (int.TryParse(protocolText, out var proto) && proto is < 0 or > 2)
            {
                warnings.Add(Localization.FormatCurrent("i18n.import.winscp.unsupported_protocol", section.Name, proto));
                continue;
            }
            var host = Decode(values.GetValueOrDefault("HostName"));
            var user = Decode(values.GetValueOrDefault("UserName"));
            if (string.IsNullOrWhiteSpace(host))
            {
                warnings.Add(Localization.FormatCurrent("i18n.import.winscp.missing_hostname", section.Name));
                continue;
            }
            var at = host.LastIndexOf('@');
            if (at >= 0)
            {
                user = host[..at];
                host = host[(at + 1)..];
            }
            entries.Add(new ImportedHostEntry(new Host
            {
                Label = ImportUtil.Clean(name, HostValidator.MaxLabelLength),
                Protocol = HostProtocol.Ssh,
                Address = ImportUtil.Clean(host, HostValidator.MaxAddressLength),
                Port = ImportUtil.ParsePort(values.GetValueOrDefault("PortNumber"), 22),
                User = ImportUtil.Clean(user, 128),
                Group = ImportUtil.Clean(group, HostValidator.MaxGroupLength),
                IdentityFile = ImportUtil.NullIfEmpty(Decode(values.GetValueOrDefault("PublicKeyFile"))),
                Notes = "Imported from WinSCP",
            }, Path.GetFileName(path)));
        }
        return new HostImportParseResult(entries, warnings);
    }

    private static string Decode(string? value) => string.IsNullOrWhiteSpace(value)
        ? string.Empty
        : Uri.UnescapeDataString(value.Replace('+', ' '));
}

public sealed class WindTermImporter : IHostImporter, IUnlockableHostImporter
{
    public string Id => "windterm";
    public string DisplayName => "WindTerm";

    public bool RequiresPassword(string path)
    {
        var file = ResolveSessionFile(path);
        if (file is null) return false;
        var profile = LoadProfile(file);
        if (!profile.MasterEnabled || string.IsNullOrWhiteSpace(profile.Fingerprint)) return false;
        try
        {
            using var doc = JsonDocument.Parse(ImportUtil.ReadAllText(file.FullName), LenientJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return false;
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                foreach (var name in new[] { "session.autoLogin", "session.oneKey" })
                {
                    if (!item.TryGetProperty(name, out var raw)) continue;
                    if (name == "session.oneKey" && raw.ValueKind == JsonValueKind.String &&
                        !string.IsNullOrWhiteSpace(raw.GetString()))
                    {
                        var oneKey = LoadOneKeys(file).GetValueOrDefault(raw.GetString()!.Trim());
                        if (oneKey is { } auth && IsEncrypted(auth)) return true;
                    }
                    else if (name == "session.autoLogin" && IsEncryptedField(raw))
                    {
                        return true;
                    }
                }
            }
            return false;
        }
        catch (Exception) { return false; }
    }

    public HostImportParseResult Parse(string path) => ParseInternal(path, null);

    public HostImportParseResult ParseWithPassword(string path, string masterPassword)
    {
        ArgumentNullException.ThrowIfNull(masterPassword);
        return ParseInternal(path, masterPassword);
    }

    private static readonly JsonDocumentOptions LenientJson = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    private static FileInfo? ResolveSessionFile(string path)
    {
        if (File.Exists(path)) return new FileInfo(path);
        return ImportUtil.EnumerateFiles(path, "user.sessions").FirstOrDefault();
    }

    private static (string Fingerprint, bool MasterEnabled) LoadProfile(FileInfo sessionsFile)
    {
        var profileDir = sessionsFile.Directory?.Parent;
        if (profileDir is null) return (string.Empty, false);
        var configPath = Path.Combine(profileDir.FullName, "user.config");
        if (!File.Exists(configPath)) return (string.Empty, false);
        try
        {
            using var doc = JsonDocument.Parse(ImportUtil.ReadAllText(configPath), LenientJson);
            var root = doc.RootElement;
            string fingerprint = Get(root, "application.fingerprint");
            var master = GetFlag(root, "application.masterPassword");
            if (root.TryGetProperty("application", out var app) && app.ValueKind == JsonValueKind.Object)
            {
                if (fingerprint.Length == 0) fingerprint = Get(app, "fingerprint");
                if (!root.TryGetProperty("application.masterPassword", out _)) master = GetFlag(app, "masterPassword");
            }
            return (fingerprint, master);
        }
        catch (Exception) { return (string.Empty, false); }
    }

    private static string Get(JsonElement root, string key) =>
        root.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : string.Empty;

    private static bool GetFlag(JsonElement root, string key)
    {
        if (!root.TryGetProperty(key, out var value)) return false;
        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.Number => value.TryGetDouble(out var d) && d == 1,
            JsonValueKind.String => value.GetString()?.Trim().ToLowerInvariant() is "true" or "1",
            _ => false,
        };
    }

    private sealed record WindTermField(string Value, bool Invalid, bool Present);

    private static WindTermField ReadField(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var raw)) return new WindTermField(string.Empty, false, false);
        return raw.ValueKind switch
        {
            JsonValueKind.String => new WindTermField((raw.GetString() ?? string.Empty).Trim(), false, true),
            JsonValueKind.Object => new WindTermField(raw.GetRawText(), false, true),
            JsonValueKind.Null => new WindTermField(string.Empty, false, true),
            _ => new WindTermField(string.Empty, true, true),
        };
    }

    private static bool IsEncryptedField(JsonElement field) => field.ValueKind switch
    {
        JsonValueKind.String => IsEncrypted(new WindTermField((field.GetString() ?? string.Empty).Trim(), false, true)),
        JsonValueKind.Object => IsEncrypted(new WindTermField(field.GetRawText(), false, true)),
        _ => false,
    };

    private static bool IsEncrypted(WindTermField field) =>
        !field.Invalid && field.Present && field.Value.Length > 0 && !field.Value.StartsWith('{') && !field.Value.StartsWith('"');

    private static Dictionary<string, WindTermField> LoadOneKeys(FileInfo sessionsFile)
    {
        var result = new Dictionary<string, WindTermField>(StringComparer.Ordinal);
        var dir = sessionsFile.Directory;
        if (dir is null) return result;
        var path = Path.Combine(dir.FullName, "onekeys.config");
        if (!File.Exists(path))
        {
            var match = dir.EnumerateFiles().FirstOrDefault(f => f.Name.Equals("onekeys.config", StringComparison.OrdinalIgnoreCase));
            if (match is null) return result;
            path = match.FullName;
        }
        try
        {
            using var doc = JsonDocument.Parse(ImportUtil.ReadAllText(path), LenientJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return result;
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var uuid = GetString(item, "uuid").Trim();
                var kind = GetString(item, "type").Trim();
                if (uuid.Length == 0) continue;
                if (kind.Length > 0 && !kind.Equals("SshOneKey", StringComparison.OrdinalIgnoreCase) &&
                    !kind.Equals("AccountOneKey", StringComparison.OrdinalIgnoreCase)) continue;
                result.TryAdd(uuid, ReadField(item, "auth"));
            }
        }
        catch (Exception) { }
        return result;
    }

    private sealed record ParsedLogin(bool Ok, bool Encrypted, bool Plaintext, string User, string? Password, string KeyPath, string? KeyPassphrase);

    private static ParsedLogin ParseLogin(WindTermField field, byte[]? material)
    {
        if (field.Invalid) return new ParsedLogin(false, false, false, string.Empty, null, string.Empty, null);
        if (!field.Present || field.Value.Length == 0)
            return new ParsedLogin(true, false, false, string.Empty, null, string.Empty, null);
        if (field.Value.StartsWith('{') || field.Value.StartsWith('"'))
        {
            try
            {
                var json = field.Value;
                if (json.StartsWith('"')) json = JsonSerializer.Deserialize<string>(json) ?? string.Empty;
                var login = ParseLoginJson(json);
                return login is null
                    ? new ParsedLogin(false, false, false, string.Empty, null, string.Empty, null)
                    : login with { Plaintext = true };
            }
            catch (JsonException) { return new ParsedLogin(false, false, false, string.Empty, null, string.Empty, null); }
        }
        if (material is null) return new ParsedLogin(false, true, false, string.Empty, null, string.Empty, null);
        if (!WindTermCrypto.TryDecryptWithMaterial(field.Value, material, out var plain)) return new ParsedLogin(false, true, false, string.Empty, null, string.Empty, null);
        try
        {
            var login = ParseLoginJson(System.Text.Encoding.UTF8.GetString(plain));
            if (login is null) return new ParsedLogin(false, true, false, string.Empty, null, string.Empty, null);
            return login with { Encrypted = true };
        }
        catch (JsonException) { return new ParsedLogin(false, true, false, string.Empty, null, string.Empty, null); }
        finally { Array.Clear(plain); }
    }

    private static ParsedLogin? ParseLoginJson(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json, LenientJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            var user = FirstString(root, "username", "user", "session.user", "login", "account");
            var enabled = true;
            if (root.TryGetProperty("PasswordEnabled", out var enabledField))
            {
                enabled = enabledField.ValueKind switch
                {
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    JsonValueKind.Null => true,
                    _ => true,
                };
            }
            var password = enabled ? FirstString(root, "Password", "password", "pass", "secret") : string.Empty;
            var keyPath = string.Empty;
            string? keyPass = null;
            if (root.TryGetProperty("Public Key", out var keyElement))
            {
                if (keyElement.ValueKind == JsonValueKind.String)
                {
                    try { using var keyDoc = JsonDocument.Parse(keyElement.GetString() ?? string.Empty, LenientJson); ReadPublicKey(keyDoc.RootElement, out keyPath, out keyPass); }
                    catch (JsonException) { }
                }
                else if (keyElement.ValueKind == JsonValueKind.Object)
                {
                    ReadPublicKey(keyElement, out keyPath, out keyPass);
                }
            }
            return new ParsedLogin(true, false, false, user, password.Length > 0 ? password : null, keyPath, keyPass);
        }
        catch (JsonException) { return null; }

        static void ReadPublicKey(JsonElement element, out string path, out string? pass)
        {
            path = string.Empty;
            pass = null;
            if (element.ValueKind != JsonValueKind.Object) return;
            foreach (var name in new[] { "windows.path", "macos.path", "linux.path" })
            {
                var candidate = FirstString(element, name).Trim();
                if (candidate.Length > 0) { path = candidate; break; }
            }
            foreach (var name in new[] { "windows.pass", "macos.pass", "linux.pass" })
            {
                var candidate = FirstString(element, name);
                if (candidate.Length > 0) { pass = candidate; break; }
            }
        }
    }

    private static HostImportParseResult ParseInternal(string path, string? masterPassword)
    {
        var files = ImportUtil.EnumerateFiles(path, "user.sessions").ToList();
        if (File.Exists(path)) files = [new FileInfo(path)];
        var entries = new List<ImportedHostEntry>();
        var warnings = new List<string>();
        var skipped = 0;
        var decryptedCount = 0;
        var needsUnlock = false;
        foreach (var file in files)
        {
            var profile = LoadProfile(file);
            var oneKeys = LoadOneKeys(file);
            byte[]? material = null;
            if (profile.Fingerprint.Length > 0)
            {
                if (profile.MasterEnabled && masterPassword is not null)
                    material = WindTermCrypto.DeriveKeyAndIv(masterPassword, profile.Fingerprint);
                else if (!profile.MasterEnabled)
                    material = WindTermCrypto.DeriveKeyAndIv(string.Empty, profile.Fingerprint);
            }
            if (profile.MasterEnabled && profile.Fingerprint.Length > 0 && masterPassword is not null)
                needsUnlock = true;
            try
            {
                using var doc = JsonDocument.Parse(ImportUtil.ReadAllText(file.FullName), LenientJson);
                if (doc.RootElement.ValueKind != JsonValueKind.Array)
                {
                    warnings.Add(Localization.FormatCurrent("i18n.import.windterm.sessions_not_array", file.Name));
                    continue;
                }
                var unreadable = 0;
                foreach (var item in doc.RootElement.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) { skipped++; continue; }
                    var protocol = GetString(item, "session.protocol");
                    var kind = string.IsNullOrWhiteSpace(protocol) || protocol.Equals("SSH", StringComparison.OrdinalIgnoreCase) ||
                               protocol.Equals("SSH2", StringComparison.OrdinalIgnoreCase)
                        ? HostProtocol.Ssh
                        : (HostProtocol?)null;
                    if (kind is null)
                    {
                        warnings.Add(Localization.FormatCurrent("i18n.import.windterm.unsupported_protocol", file.Name, protocol));
                        skipped++;
                        continue;
                    }
                    var target = GetString(item, "session.target");
                    if (string.IsNullOrWhiteSpace(target)) { skipped++; continue; }
                    var user = GetString(item, "session.user");
                    var at = target.LastIndexOf('@');
                    var targetUser = string.Empty;
                    if (at >= 0) { targetUser = target[..at]; target = target[(at + 1)..]; }
                    var keyPath = FirstNonEmpty(
                        GetString(item, "session.identityFile"), GetString(item, "ssh.identityFilePath.windows"),
                        GetString(item, "ssh.identityFilePath.macos"), GetString(item, "ssh.identityFilePath.linux"),
                        GetString(item, "ssh.identityFilePath"));
                    string? passwordCandidate = null;
                    if (kind == HostProtocol.Ssh)
                    {
                        var oneKeyId = GetString(item, "session.oneKey").Trim();
                        var loginField = ReadField(item, "session.autoLogin");
                        var linked = false;
                        if (oneKeyId.Length > 0 && oneKeys.TryGetValue(oneKeyId, out var auth))
                        {
                            loginField = auth;
                            linked = true;
                        }
                        if (loginField.Present)
                        {
                            if (IsEncrypted(loginField) && profile.MasterEnabled && profile.Fingerprint.Length > 0)
                                needsUnlock = true;
                            var login = ParseLogin(loginField, material);
                            if (login.Ok)
                            {
                                if (login.Encrypted) decryptedCount++;
                                if (linked)
                                {
                                    if (login.User.Length > 0) user = login.User;
                                    passwordCandidate = login.Password;
                                }
                                else
                                {
                                    if (user.Length == 0 && login.User.Length > 0) user = login.User;
                                    passwordCandidate = login.Password;
                                }
                                if (keyPath.Length == 0 && login.KeyPath.Length > 0) keyPath = login.KeyPath;
                            }
                            else
                            {
                                unreadable++;
                                if (login.Encrypted || IsEncrypted(loginField))
                                    warnings.Add(Localization.FormatCurrent("i18n.import.windterm.login_locked", file.Name));
                            }
                        }
                    }
                    if (user.Length == 0) user = targetUser;
                    var entry = S4ImportUtil.EntryFromValues(file.Name, GetString(item, "session.label"), target,
                        GetString(item, "session.port"), user, "SSH",
                        GetString(item, "session.group").Replace('>', '/'), "Imported from WindTerm", passwordCandidate);
                    if (entry is null) { skipped++; continue; }
                    if (string.IsNullOrWhiteSpace(entry.Host.IdentityFile) && keyPath.Length > 0)
                        entry = entry with { Host = entry.Host with { IdentityFile = ImportUtil.Clean(keyPath, 4096) } };
                    entries.Add(entry);
                }
                if (unreadable > 0 && !needsUnlock)
                    warnings.Add(Localization.FormatCurrent("i18n.import.windterm.login_unreadable", file.Name, unreadable));
            }
            catch (Exception ex) when (ex is JsonException or IOException) { warnings.Add($"{file.Name}: {ex.Message}"); }
            finally { if (material is not null) Array.Clear(material); }
        }
        if (masterPassword is not null && decryptedCount == 0 && files.Any(file => new WindTermImporter().RequiresPassword(file.FullName)))
            throw new InvalidDataException(Localization.TCurrent("i18n.import.windterm.bad_master_password"));
        return new HostImportParseResult(entries, warnings, skipped);
    }

    private static string FirstNonEmpty(params string[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? string.Empty;

    private static string FirstString(JsonElement obj, params string[] names)
    {
        foreach (var name in names)
            if (obj.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String)
                return value.GetString() ?? string.Empty;
        return string.Empty;
    }

    private static string GetString(JsonElement obj, string property)
    {
        if (!obj.TryGetProperty(property, out var value)) return string.Empty;
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? string.Empty,
            JsonValueKind.Number => value.ToString(),
            _ => string.Empty,
        };
    }
}

public sealed class ElectermImporter : IHostImporter
{
    public string Id => "electerm";
    public string DisplayName => "Electerm";

    public HostImportParseResult Parse(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("Electerm export not found", path);
        using var doc = JsonDocument.Parse(ImportUtil.ReadAllText(path), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidDataException("not an Electerm bookmarks export");
        var root = doc.RootElement;
        var bookmarks = root.TryGetProperty("bookmarks", out var b) && b.ValueKind == JsonValueKind.Array ? b.EnumerateArray().ToList() : [];
        var groups = root.TryGetProperty("bookmarkGroups", out var g) && g.ValueKind == JsonValueKind.Array ? g.EnumerateArray().ToList() : [];
        if (bookmarks.Count == 0 && groups.Count == 0) throw new InvalidDataException("not an Electerm bookmarks export");
        var groupMap = new Dictionary<string, (string Title, string? Parent)>(StringComparer.Ordinal);
        foreach (var group in groups)
        {
            var id = GetString(group, "id");
            if (id.Length > 0) groupMap[id] = (GetString(group, "title"), null);
        }
        var parent = new Dictionary<string, string>(StringComparer.Ordinal);
        var owner = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var group in groups)
        {
            var id = GetString(group, "id");
            if (group.TryGetProperty("bookmarkGroups", out var children) && children.ValueKind == JsonValueKind.Array)
                foreach (var c in children.EnumerateArray())
                {
                    var cid = c.GetString() ?? string.Empty;
                    if (cid.Length > 0 && cid != id && !parent.ContainsKey(cid)) parent[cid] = id;
                }
            if (group.TryGetProperty("bookmarkIds", out var ids) && ids.ValueKind == JsonValueKind.Array)
                foreach (var c in ids.EnumerateArray())
                {
                    var cid = c.GetString() ?? string.Empty;
                    if (cid.Length > 0 && !owner.ContainsKey(cid)) owner[cid] = id;
                }
        }
        string GroupPath(string id)
        {
            var titles = new List<string>();
            var seen = new HashSet<string>();
            for (var current = id; current.Length > 0 && groupMap.ContainsKey(current) && seen.Add(current);)
            {
                if (current != "default" && groupMap[current].Title is { Length: > 0 } title) titles.Add(title);
                current = parent.GetValueOrDefault(current) ?? string.Empty;
            }
            titles.Reverse();
            return string.Join('/', titles);
        }
        var entries = new List<ImportedHostEntry>();
        var warnings = new List<string>();
        foreach (var bookmark in bookmarks)
        {
            var type = GetString(bookmark, "type");
            if (type.Length > 0 && !type.Equals("ssh", StringComparison.OrdinalIgnoreCase) && !type.Equals("telnet", StringComparison.OrdinalIgnoreCase))
            {
                warnings.Add(Localization.FormatCurrent("i18n.import.electerm.unsupported_type", type));
                continue;
            }
            var kind = type.Equals("telnet", StringComparison.OrdinalIgnoreCase) ? HostProtocol.Telnet : HostProtocol.Ssh;
            var host = GetString(bookmark, "host");
            if (host.Length == 0) continue;
            var id = GetString(bookmark, "id");
            var portText = bookmark.TryGetProperty("port", out var p) ? (p.ValueKind == JsonValueKind.Number ? p.ToString() : p.GetString()) : null;
            entries.Add(new ImportedHostEntry(new Host
            {
                Label = ImportUtil.Clean(GetString(bookmark, "title") is { Length: > 0 } t ? t : host, HostValidator.MaxLabelLength),
                Protocol = kind,
                Address = ImportUtil.Clean(host, HostValidator.MaxAddressLength),
                Port = ImportUtil.ParsePort(portText, HostDefaults.DefaultPort(kind)),
                User = ImportUtil.Clean(kind == HostProtocol.Telnet ? string.Empty : GetString(bookmark, "username"), 128),
                Group = ImportUtil.Clean(GroupPath(owner.GetValueOrDefault(id) ?? string.Empty), HostValidator.MaxGroupLength),
                Notes = Localization.TCurrent("i18n.import.electerm.import_note"),
            }, Path.GetFileName(path)));
        }
        return new HostImportParseResult(entries, warnings);
    }

    private static string GetString(JsonElement obj, string property) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(property, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? string.Empty
            : string.Empty;
}

/// <summary>Targeted reader for Tabby's config.yaml: profiles, groups and ssh options.</summary>
public sealed class TabbyImporter : IHostImporter
{
    public string Id => "tabby";
    public string DisplayName => "Tabby";

    public HostImportParseResult Parse(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("Tabby config not found", path);
        var text = ImportUtil.ReadAllText(path);
        if (Regex.IsMatch(text, @"(?m)^encrypted:\s*true\s*$"))
            throw new InvalidDataException("Tabby configuration is encrypted; unlock it in Tabby first");
        var entries = new List<ImportedHostEntry>();
        var warnings = new List<string>();
        var lines = text.Replace("\r\n", "\n").Split('\n');

        var groups = new Dictionary<string, (string Name, string? Parent)>(StringComparer.Ordinal);
        var inGroups = false;
        var inProfiles = false;
        string? groupId = null;
        string? profileName = null;
        string? profileGroup = null;
        string? profileType = null;
        string? host = null;
        string? user = null;
        string? port = null;
        var profileDepth = -1;

        void FlushProfile()
        {
            if (profileType is not null && profileType.Equals("ssh", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(host))
            {
                var groupPath = BuildGroupPath(groups, profileGroup);
                entries.Add(new ImportedHostEntry(new Host
                {
                    Label = ImportUtil.Clean(profileName is { Length: > 0 } n ? n : host, HostValidator.MaxLabelLength),
                    Address = ImportUtil.Clean(host, HostValidator.MaxAddressLength),
                    Port = ImportUtil.ParsePort(port, 22),
                    User = ImportUtil.Clean(user, 128),
                    Group = ImportUtil.Clean(groupPath, HostValidator.MaxGroupLength),
                    Notes = "Imported from Tabby",
                }, Path.GetFileName(path)));
            }
            profileName = null; profileGroup = null; profileType = null; host = null; user = null; port = null; profileDepth = -1;
        }

        foreach (var raw in lines)
        {
            if (string.IsNullOrWhiteSpace(raw) || raw.TrimStart().StartsWith('#')) continue;
            var indent = raw.Length - raw.TrimStart().Length;
            var line = raw.Trim();
            if (indent == 0)
            {
                FlushProfile();
                inGroups = line.StartsWith("groups:");
                inProfiles = line.StartsWith("profiles:");
                groupId = null;
                continue;
            }
            if (inGroups)
            {
                if (line.StartsWith("- "))
                {
                    groupId = null; groupId = null;
                    ProcessGroupLine(line[2..].Trim(), ref groupId, groups);
                }
                else if (groupId is not null)
                {
                    var (key, value) = SplitYaml(line);
                    if (key == "name" && value.Length > 0)
                    {
                        var existing = groups[groupId];
                        groups[groupId] = (Unquote(value), existing.Parent);
                    }
                    else if (key == "parentGroupId" && value.Length > 0)
                    {
                        var existing = groups[groupId];
                        groups[groupId] = (existing.Name, Unquote(value));
                    }
                }
                continue;
            }
            if (inProfiles)
            {
                if (line.StartsWith("- "))
                {
                    FlushProfile();
                    profileDepth = indent;
                    var (key, value) = SplitYaml(line[2..].Trim());
                    ApplyProfileField(key, value, ref profileType, ref profileName, ref profileGroup, ref host, ref user, ref port);
                }
                else if (profileDepth >= 0)
                {
                    var (key, value) = SplitYaml(line);
                    if (key == "type") profileType = Unquote(value);
                    else ApplyProfileField(key, value, ref profileType, ref profileName, ref profileGroup, ref host, ref user, ref port);
                }
            }
        }
        FlushProfile();
        return new HostImportParseResult(entries, warnings);
    }

    private static void ProcessGroupLine(string text, ref string? groupId, Dictionary<string, (string Name, string? Parent)> groups)
    {
        var (key, value) = SplitYaml(text);
        if (key == "id")
        {
            groupId = Unquote(value);
            if (groupId.Length > 0) groups.TryAdd(groupId, (string.Empty, null));
        }
    }

    private static void ApplyProfileField(string key, string value, ref string? type, ref string? name, ref string? group, ref string? host, ref string? user, ref string? port)
    {
        var cleaned = Unquote(value);
        switch (key)
        {
            case "type": type = cleaned; break;
            case "name": name = cleaned; break;
            case "group": group = cleaned; break;
            case "host": host = cleaned; break;
            case "user": user = cleaned; break;
            case "port": port = cleaned; break;
        }
    }

    private static string BuildGroupPath(Dictionary<string, (string Name, string? Parent)> groups, string? id)
    {
        var names = new List<string>();
        var seen = new HashSet<string>();
        var current = id ?? string.Empty;
        while (current.Length > 0 && groups.TryGetValue(current, out var group) && seen.Add(current))
        {
            if (group.Name.Length > 0) names.Add(group.Name);
            current = group.Parent ?? string.Empty;
        }
        names.Reverse();
        return string.Join('/', names);
    }

    private static (string Key, string Value) SplitYaml(string line)
    {
        var idx = line.IndexOf(':');
        if (idx <= 0) return (line, string.Empty);
        return (line[..idx].Trim(), line[(idx + 1)..].Trim());
    }

    private static string Unquote(string value)
    {
        var v = value.Trim();
        if (v.Length >= 2 && ((v[0] == '"' && v[^1] == '"') || (v[0] == '\'' && v[^1] == '\''))) return v[1..^1];
        return v is "null" or "~" ? string.Empty : v;
    }
}
