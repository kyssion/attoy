using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using Attoy.Core.Hosts;
using Attoy.Core.I18n;

namespace Attoy.Import;

/// <summary>
/// Minimal dependency-free XLSX host directory reader/writer. Uses inline strings for export
/// and reads sharedStrings/inlineStr/number cells on import.
/// Columns: 分组, 名称, 地址, 端口, 用户, 协议, 认证方式, 私钥, 标签, 备注, 起始目录, 登录后命令.
/// </summary>
public sealed class ExcelHostImporter : IHostImporter
{
    public string Id => "excel";
    public string DisplayName => Localization.TCurrent("i18n.import.excel.display_name");

    public HostImportParseResult Parse(string path) => ExcelHostDirectory.Parse(path);
}

public static class ExcelHostDirectory
{
    public static readonly string[] Columns =
        ["分组", "名称", "地址", "端口", "用户", "协议", "认证方式", "私钥", "标签", "备注", "起始目录", "登录后命令"];

    public static HostImportParseResult Parse(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("Excel host directory not found", path);
        var rows = ReadRows(path);
        var entries = new List<ImportedHostEntry>();
        var warnings = new List<string>();
        var skipped = 0;
        if (rows.Count == 0)
        {
            warnings.Add(Localization.TCurrent("i18n.import.excel.file_empty"));
            return new HostImportParseResult(entries, warnings, 1);
        }
        var header = rows[0].Select(c => c.Trim()).ToList();
        var index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < header.Count; i++) index.TryAdd(header[i], i);
        int Col(IReadOnlyList<string> row, params string[] names)
        {
            foreach (var name in names)
                if (index.TryGetValue(name, out var idx) && idx < row.Count) return idx;
            return -1;
        }
        var cGroup = Col(header, "分组", "group");
        var cName = Col(header, "名称", "name", "label");
        var cAddress = Col(header, "地址", "host", "address");
        var cPort = Col(header, "端口", "port");
        var cUser = Col(header, "用户", "user", "username");
        var cProtocol = Col(header, "协议", "protocol");
        var cAuth = Col(header, "认证方式", "auth");
        var cKey = Col(header, "私钥", "identityfile");
        var cTags = Col(header, "标签", "tags");
        var cNotes = Col(header, "备注", "notes");
        var cFolder = Col(header, "起始目录", "startfolder");
        var cLogin = Col(header, "登录后命令", "logincommand");
        if (cAddress < 0)
        {
            warnings.Add(Localization.TCurrent("i18n.import.excel.missing_address_column"));
            return new HostImportParseResult(entries, warnings, 1);
        }
        for (var r = 1; r < rows.Count; r++)
        {
            var row = rows[r];
            if (row.All(string.IsNullOrWhiteSpace)) continue;
            string Get(int idx) => idx >= 0 && idx < row.Count ? row[idx].Trim() : string.Empty;
            var address = Get(cAddress);
            var name = Get(cName);
            if (address.Length == 0)
            {
                skipped++;
                warnings.Add(Localization.FormatCurrent("i18n.import.excel.row_address_empty", r + 1));
                continue;
            }
            if (name.Length == 0) name = address;
            HostProtocol protocol = HostProtocol.Ssh;
            var protocolText = Get(cProtocol);
            if (protocolText.Length > 0 && !TryParseProtocol(protocolText, out protocol))
            {
                skipped++;
                warnings.Add(Localization.FormatCurrent("i18n.import.excel.row_unsupported_protocol", r + 1, protocolText));
                continue;
            }
            HostAuthMethod auth = HostAuthMethod.Auto;
            var authText = Get(cAuth);
            if (authText.Length > 0) auth = ParseAuth(authText);
            var port = ImportUtil.ParsePort(Get(cPort), HostDefaults.DefaultPort(protocol));
            var tags = Get(cTags).Split([',', '，', ';', '；', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var host = new Host
            {
                Label = ImportUtil.Clean(name, HostValidator.MaxLabelLength),
                Group = ImportUtil.Clean(Get(cGroup), HostValidator.MaxGroupLength),
                Address = ImportUtil.Clean(address, HostValidator.MaxAddressLength),
                Port = port,
                User = ImportUtil.Clean(Get(cUser), 128),
                Protocol = protocol,
                AuthMethod = auth,
                IdentityFile = ImportUtil.NullIfEmpty(Get(cKey)),
                Tags = tags,
                Notes = ImportUtil.Clean(Get(cNotes), HostValidator.MaxNotesLength),
                StartFolder = ImportUtil.NullIfEmpty(Get(cFolder)),
                LoginCommand = ImportUtil.NullIfEmpty(Get(cLogin)),
            };
            var errors = HostValidator.Validate(host);
            if (errors.Count > 0)
            {
                skipped++;
                warnings.Add(Localization.FormatCurrent("i18n.import.excel.row_errors", r + 1, name, string.Join(Localization.TCurrent("i18n.import.common.list_separator"), errors)));
                continue;
            }
            entries.Add(new ImportedHostEntry(host, Path.GetFileName(path)));
        }
        return new HostImportParseResult(entries, warnings, skipped);
    }

    public static void Export(IEnumerable<Host> hosts, string path)
    {
        var rows = new List<IReadOnlyList<string>> { Columns };
        foreach (var host in hosts.OrderBy(h => h.Group, StringComparer.OrdinalIgnoreCase).ThenBy(h => h.Label, StringComparer.OrdinalIgnoreCase))
        {
            rows.Add([
                host.Group, host.Label, host.Address, host.Port > 0 ? host.Port.ToString() : string.Empty,
                host.User, host.Protocol.ToString(), host.AuthMethod.ToString(),
                host.IdentityFile ?? string.Empty, string.Join(", ", host.Tags), host.Notes,
                host.StartFolder ?? string.Empty, host.LoginCommand ?? string.Empty,
            ]);
        }
        WriteRows(path, rows);
    }

    private static bool TryParseProtocol(string text, out HostProtocol protocol)
    {
        if (Enum.TryParse<HostProtocol>(text.Trim(), ignoreCase: true, out protocol)) return true;
        protocol = text.Trim().ToLowerInvariant() switch
        {
            "ssh" => HostProtocol.Ssh,
            "telnet" => HostProtocol.Telnet,
            "serial" or "串口" => HostProtocol.Serial,
            "adb" => HostProtocol.Adb,
            "mosh" => HostProtocol.Mosh,
            "et" => HostProtocol.Et,
            "ftp" or "ftps" => HostProtocol.Ftp,
            "rdp" => HostProtocol.Rdp,
            "vnc" => HostProtocol.Vnc,
            "spice" => HostProtocol.Spice,
            _ => HostProtocol.Ssh,
        };
        return text.Trim().ToLowerInvariant() is "ssh" or "telnet" or "serial" or "串口" or "adb" or "mosh" or "et" or "ftp" or "ftps" or "rdp" or "vnc" or "spice";
    }

    private static HostAuthMethod ParseAuth(string text) => text.Trim().ToLowerInvariant() switch
    {
        "password" or "密码" => HostAuthMethod.Password,
        "privatekey" or "私钥" or "key" => HostAuthMethod.PrivateKey,
        "agent" or "sshagent" => HostAuthMethod.Agent,
        "kerberos" or "kerberosgssapi" or "gssapi" => HostAuthMethod.KerberosGssapi,
        _ => HostAuthMethod.Auto,
    };

    public static void WriteRows(string path, IReadOnlyList<IReadOnlyList<string>> rows)
    {
        var sheet = new StringBuilder();
        sheet.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
        sheet.Append("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>");
        for (var r = 0; r < rows.Count; r++)
        {
            sheet.Append($"<row r=\"{r + 1}\">");
            for (var c = 0; c < rows[r].Count; c++)
            {
                var reference = ColumnName(c) + (r + 1);
                var value = rows[r][c] ?? string.Empty;
                sheet.Append($"<c r=\"{reference}\" t=\"inlineStr\"><is><t xml:space=\"preserve\">{Escape(value)}</t></is></c>");
            }
            sheet.Append("</row>");
        }
        sheet.Append("</sheetData></worksheet>");

        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
        WriteEntry(zip, "[Content_Types].xml",
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
            "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
            "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
            "<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>" +
            "<Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>" +
            "</Types>");
        WriteEntry(zip, "_rels/.rels",
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
            "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>" +
            "</Relationships>");
        WriteEntry(zip, "xl/workbook.xml",
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">" +
            "<sheets><sheet name=\"Hosts\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>");
        WriteEntry(zip, "xl/_rels/workbook.xml.rels",
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
            "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/>" +
            "</Relationships>");
        WriteEntry(zip, "xl/worksheets/sheet1.xml", sheet.ToString());
    }

    private static void WriteEntry(ZipArchive zip, string name, string content)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(content);
    }

    public static List<List<string>> ReadRows(string path)
    {
        using var stream = File.OpenRead(path);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        var shared = new List<string>();
        var sharedEntry = zip.GetEntry("xl/sharedStrings.xml");
        if (sharedEntry is not null)
        {
            using var s = sharedEntry.Open();
            var doc = XDocument.Load(s);
            XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            foreach (var si in doc.Descendants(ns + "si"))
                shared.Add(string.Concat(si.Descendants(ns + "t").Select(t => t.Value)));
        }
        var sheetNames = new List<string>();
        var workbook = zip.GetEntry("xl/workbook.xml");
        if (workbook is not null)
        {
            using var s = workbook.Open();
            var doc = XDocument.Load(s);
            XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            foreach (var sheet in doc.Descendants(ns + "sheet"))
            {
                var rid = sheet.Attributes().FirstOrDefault(a => a.Name.LocalName == "id")?.Value;
                if (!string.IsNullOrEmpty(rid)) sheetNames.Add(rid);
            }
        }
        var sheetEntry = ResolveSheetEntry(zip, sheetNames.FirstOrDefault()) ?? zip.Entries.FirstOrDefault(e => e.FullName.StartsWith("xl/worksheets/sheet", StringComparison.OrdinalIgnoreCase) && e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase));
        if (sheetEntry is null) return [];
        using var sheetStream = sheetEntry.Open();
        var sheetDoc = XDocument.Load(sheetStream);
        XNamespace sns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var rows = new List<List<string>>();
        foreach (var row in sheetDoc.Descendants(sns + "row"))
        {
            var values = new Dictionary<int, string>();
            var maxCol = -1;
            foreach (var cell in row.Elements(sns + "c"))
            {
                var reference = cell.Attribute("r")?.Value ?? string.Empty;
                var col = ColumnIndex(reference);
                if (col < 0) { col = maxCol + 1; }
                maxCol = Math.Max(maxCol, col);
                var type = cell.Attribute("t")?.Value;
                string value;
                if (type == "inlineStr")
                    value = string.Concat(cell.Descendants(sns + "t").Select(t => t.Value));
                else if (type == "s")
                {
                    var index = int.TryParse(cell.Value.Trim(), out var idx) ? idx : -1;
                    value = index >= 0 && index < shared.Count ? shared[index] : string.Empty;
                }
                else
                    value = cell.Value;
                values[col] = value;
            }
            var last = values.Count == 0 ? 0 : values.Keys.Max();
            var list = new List<string>(last + 1);
            for (var i = 0; i <= last; i++) list.Add(values.GetValueOrDefault(i) ?? string.Empty);
            rows.Add(list);
        }
        return rows;
    }

    private static ZipArchiveEntry? ResolveSheetEntry(ZipArchive zip, string? fallbackSheetRid)
    {
        // Parse workbook rels to map rId -> target path; fall back to sheet1.
        var rels = zip.GetEntry("xl/_rels/workbook.xml.rels");
        if (rels is null) return zip.GetEntry("xl/worksheets/sheet1.xml");
        if (string.IsNullOrEmpty(fallbackSheetRid)) return zip.GetEntry("xl/worksheets/sheet1.xml");
        using var s = rels.Open();
        var doc = XDocument.Load(s);
        var rel = doc.Root?.Elements().FirstOrDefault(e => e.Attribute("Id")?.Value == fallbackSheetRid);
        var target = rel?.Attribute("Target")?.Value;
        if (string.IsNullOrEmpty(target)) return zip.GetEntry("xl/worksheets/sheet1.xml");
        target = target.TrimStart('/');
        if (!target.StartsWith("xl/", StringComparison.Ordinal)) target = "xl/" + target;
        return zip.GetEntry(target) ?? zip.GetEntry("xl/worksheets/sheet1.xml");
    }

    public static string ColumnName(int zeroBased)
    {
        var name = string.Empty;
        var n = zeroBased + 1;
        while (n > 0)
        {
            var rem = (n - 1) % 26;
            name = (char)('A' + rem) + name;
            n = (n - 1) / 26;
        }
        return name;
    }

    public static int ColumnIndex(string reference)
    {
        var index = 0;
        var any = false;
        foreach (var ch in reference)
        {
            if (!char.IsLetter(ch)) break;
            any = true;
            index = index * 26 + (char.ToUpperInvariant(ch) - 'A' + 1);
        }
        return any ? index - 1 : -1;
    }

    private static string Escape(string value) => value
        .Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
}
