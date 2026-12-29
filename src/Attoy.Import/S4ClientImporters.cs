using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Attoy.Core.Hosts;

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
            var values = S4ImportUtil.ParseKeyValues(File.ReadAllText(file.FullName));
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
                warnings.Add($"{file.Name}: 跳过不支持的 SecureCRT 协议 {protocol}");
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
                using var doc = JsonDocument.Parse(File.ReadAllText(file.FullName), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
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
            catch (JsonException ex) { warnings.Add($"{file.Name}: JSON 解析失败：{ex.Message}"); }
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
            return ParseYaml(File.ReadAllText(path), Path.GetFileName(path));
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
                    var parsed = ParseYaml(File.ReadAllText(file.FullName), file.Name);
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

public sealed class UniTermImporter : IHostImporter
{
    public string Id => "uniterm";
    public string DisplayName => "UniTerm";
    public HostImportParseResult Parse(string path)
    {
        var warnings = new List<string>();
        try
        {
            var text = File.Exists(path) ? File.ReadAllText(path) : File.ReadAllText(ImportUtil.EnumerateFiles(path, ".json").FirstOrDefault()?.FullName ?? path);
            if (text.Contains("\"encrypted\"", StringComparison.OrdinalIgnoreCase) && !text.Contains("\"host\"", StringComparison.OrdinalIgnoreCase))
            {
                warnings.Add("UniTerm 导出已加密：需要先设置解锁密码（当前跳过加密导出）");
                return new HostImportParseResult([], warnings, 1);
            }
            var parsed = JsonHostCollectionImporter.ParseText(text, Path.GetFileName(path), "UniTerm", "Imported from UniTerm（密码字段已忽略）");
            warnings.AddRange(parsed.Warnings);
            return new HostImportParseResult(parsed.Entries, warnings, parsed.Skipped);
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            warnings.Add("UniTerm 解析失败：" + ex.Message);
            return new HostImportParseResult([], warnings, 1);
        }
    }
}

public sealed class NetcattyImporter : IHostImporter
{
    public string Id => "netcatty";
    public string DisplayName => "Netcatty";
    public HostImportParseResult Parse(string path)
    {
        var warnings = new List<string>();
        try
        {
            var text = File.Exists(path) ? File.ReadAllText(path) : File.ReadAllText(ImportUtil.EnumerateFiles(path, ".json").FirstOrDefault()?.FullName ?? path);
            var parsed = JsonHostCollectionImporter.ParseText(text, Path.GetFileName(path), "Netcatty", "Imported from Netcatty", inspectPasswords: true, warnings);
            return parsed;
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            warnings.Add("Netcatty 解析失败：" + ex.Message);
            return new HostImportParseResult([], warnings, 1);
        }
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
            var text = File.ReadAllText(file.FullName);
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
            catch (Exception ex) when (ex is System.Xml.XmlException or InvalidOperationException) { warnings.Add($"{file.Name}: XML 解析失败：{ex.Message}"); }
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
                var doc = XDocument.Parse(File.ReadAllText(file.FullName), LoadOptions.None);
                foreach (var node in doc.Descendants().Where(e => e.Name.LocalName.Equals("Node", StringComparison.OrdinalIgnoreCase)))
                {
                    var hostname = node.Attribute("Hostname")?.Value ?? string.Empty;
                    if (hostname.Length == 0) continue;
                    var protocol = node.Attribute("Protocol")?.Value ?? "SSH2";
                    if (protocol.StartsWith("RDP", StringComparison.OrdinalIgnoreCase) || protocol.StartsWith("VNC", StringComparison.OrdinalIgnoreCase))
                    {
                        warnings.Add($"{file.Name}: 跳过桌面协议节点 {node.Attribute("Name")?.Value} ({protocol})");
                        continue;
                    }
                    var entry = S4ImportUtil.EntryFromValues(file.Name, node.Attribute("Name")?.Value ?? "", hostname,
                        node.Attribute("Port")?.Value ?? "", node.Attribute("Username")?.Value ?? "", protocol,
                        "", "Imported from mRemoteNG");
                    if (entry is not null) entries.Add(entry);
                }
            }
            catch (Exception ex) when (ex is System.Xml.XmlException or InvalidOperationException) { warnings.Add($"{file.Name}: XML 解析失败：{ex.Message}"); }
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
                var parsed = ParseText(File.ReadAllText(file.FullName), file.Name, label, note, inspectPasswords, warnings);
                entries.AddRange(parsed.Entries);
                warnings.AddRange(parsed.Warnings);
                skipped += parsed.Skipped;
            }
            catch (JsonException ex) { warnings.Add($"{file.Name}: JSON 解析失败：{ex.Message}"); skipped++; }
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
            warnings.Add($"{source}: 检测到 {plaintextPasswords} 个明文密码，需用户确认后才可导入（满足条件的已作为候选，不自动写入保险库）");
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
