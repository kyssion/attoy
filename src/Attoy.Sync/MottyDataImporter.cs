using System.Text;
using System.Text.Json;
using Attoy.Core.Highlights;
using Attoy.Core.Hosts;
using Attoy.Core.I18n;
using Attoy.Core.Records;
using Attoy.Core.Snippets;
using Microsoft.Data.Sqlite;

namespace Attoy.Sync;

public sealed record MottyImportOptions
{
    public bool ImportHosts { get; init; } = true;
    public bool ImportSnippets { get; init; } = true;
    public bool ImportHighlights { get; init; } = true;
    public bool ImportKnownHosts { get; init; } = true;
    public bool ImportSchemes { get; init; } = true;
    public string? KnownHostsPath { get; init; }
    public string? SchemesDirectory { get; init; }
}

public sealed record MottyImportPreview(
    int HostCount,
    int SnippetCount,
    int HighlightCount,
    int UnsupportedRecordCount,
    bool HasKnownHosts,
    int SchemeCount,
    IReadOnlyList<string> Warnings);

public sealed record MottyImportResult(
    int ImportedHosts,
    int ImportedSnippets,
    int ImportedHighlights,
    int Skipped,
    int FilesRestored,
    MottyImportPreview Preview);

public sealed class MottyImportException : Exception
{
    public MottyImportException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>
/// Read-only importer for Motty 0.5.x data directories (config.db records,
/// known_hosts and schemes/*.xresources). Secrets in Motty's vault are never read.
/// </summary>
public static class MottyDataImporter
{
    private sealed record RawRecord(string Kind, string Id, byte[] Payload);

    public static MottyImportPreview Preview(string mottyDataDirectory)
    {
        var records = ReadRecords(mottyDataDirectory);
        var warnings = new List<string>();
        var hosts = 0;
        var snippets = 0;
        var highlights = 0;
        var unsupported = 0;
        foreach (var record in records)
        {
            switch (record.Kind)
            {
                case RecordKinds.Host:
                    if (TryReadData(record.Payload, out _)) hosts++;
                    else warnings.Add(Localization.FormatCurrent("i18n.sync.motty.skip_unreadable_host", record.Id));
                    break;
                case RecordKinds.Snippet:
                    if (TryReadData(record.Payload, out _)) snippets++;
                    else warnings.Add(Localization.FormatCurrent("i18n.sync.motty.skip_unreadable_snippet", record.Id));
                    break;
                case RecordKinds.Highlight:
                    if (TryReadData(record.Payload, out _)) highlights++;
                    else warnings.Add(Localization.FormatCurrent("i18n.sync.motty.skip_unreadable_highlight", record.Id));
                    break;
                default:
                    unsupported++;
                    break;
            }
        }
        if (unsupported > 0)
            warnings.Add(Localization.FormatCurrent("i18n.sync.motty.unsupported_records", unsupported));
        var knownHosts = Path.Combine(mottyDataDirectory, "known_hosts");
        var schemes = Path.Combine(mottyDataDirectory, "schemes");
        var schemeCount = Directory.Exists(schemes)
            ? Directory.EnumerateFiles(schemes, "*.xresources", SearchOption.TopDirectoryOnly).Count()
            : 0;
        return new MottyImportPreview(hosts, snippets, highlights, unsupported,
            File.Exists(knownHosts), schemeCount, warnings);
    }

    public static MottyImportResult Import(IRecordStore target, string mottyDataDirectory, MottyImportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        options ??= new MottyImportOptions();
        var preview = Preview(mottyDataDirectory);
        var records = ReadRecords(mottyDataDirectory);
        var warnings = new List<string>(preview.Warnings);
        var importedHosts = 0;
        var importedSnippets = 0;
        var importedHighlights = 0;
        var skipped = 0;
        var files = 0;

        var hostCatalog = new HostCatalog(target);
        var existingHosts = hostCatalog.List().ToList();
        var snippetCatalog = new SnippetCatalog(target);
        var existingSnippetIds = snippetCatalog.List().Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        var highlightCatalog = new HighlightCatalog(target);
        var existingHighlightIds = highlightCatalog.List().Select(h => h.Id).ToHashSet(StringComparer.Ordinal);

        foreach (var record in records)
        {
            try
            {
                if (record.Kind == RecordKinds.Host && options.ImportHosts)
                {
                    if (!TryReadData(record.Payload, out var data)) { skipped++; continue; }
                    var host = MapHost(record.Id, data, warnings);
                    if (host is null) { skipped++; continue; }
                    if (existingHosts.Any(h => h.Protocol == host.Protocol &&
                        string.Equals(h.Address, host.Address, StringComparison.OrdinalIgnoreCase) &&
                        h.Port == host.Port && string.Equals(h.User, host.User, StringComparison.Ordinal)))
                    {
                        skipped++;
                        continue;
                    }
                    if (hostCatalog.Get(host.Id) is not null)
                        host = host with { Id = HostId.Create(host.Protocol, host.Address, host.Port, host.User) };
                    if (hostCatalog.Get(host.Id) is not null) { skipped++; continue; }
                    hostCatalog.Add(host);
                    existingHosts.Add(host);
                    importedHosts++;
                }
                else if (record.Kind == RecordKinds.Snippet && options.ImportSnippets)
                {
                    if (!TryReadData(record.Payload, out var data)) { skipped++; continue; }
                    var snippet = MapSnippet(record.Id, data, warnings);
                    if (snippet is null) { skipped++; continue; }
                    if (existingSnippetIds.Contains(snippet.Id)) { skipped++; continue; }
                    snippetCatalog.Add(snippet);
                    existingSnippetIds.Add(snippet.Id);
                    importedSnippets++;
                }
                else if (record.Kind == RecordKinds.Highlight && options.ImportHighlights)
                {
                    if (!TryReadData(record.Payload, out var data)) { skipped++; continue; }
                    var highlight = MapHighlight(record.Id, data, warnings);
                    if (highlight is null) { skipped++; continue; }
                    if (existingHighlightIds.Contains(highlight.Id)) { skipped++; continue; }
                    if (highlightCatalog.List().Count >= HighlightValidator.MaxRules)
                    {
                        warnings.Add(Localization.TCurrent("i18n.sync.motty.highlight_limit_reached"));
                        skipped++;
                        continue;
                    }
                    highlightCatalog.Add(highlight);
                    existingHighlightIds.Add(highlight.Id);
                    importedHighlights++;
                }
                else
                {
                    skipped++;
                }
            }
            catch (Exception ex) when (ex is HostValidationException or SnippetValidationException or HighlightValidationException or ConfigStoreException or ConfigConflictException or JsonException)
            {
                skipped++;
                warnings.Add(Localization.FormatCurrent("i18n.sync.motty.skip_record", record.Kind, record.Id, ex.Message));
            }
        }

        if (options.ImportKnownHosts && !string.IsNullOrWhiteSpace(options.KnownHostsPath))
        {
            var source = Path.Combine(mottyDataDirectory, "known_hosts");
            if (File.Exists(source))
            {
                MergeKnownHosts(source, options.KnownHostsPath);
                files++;
            }
        }
        if (options.ImportSchemes && !string.IsNullOrWhiteSpace(options.SchemesDirectory))
        {
            var sourceDir = Path.Combine(mottyDataDirectory, "schemes");
            if (Directory.Exists(sourceDir))
            {
                Directory.CreateDirectory(options.SchemesDirectory);
                foreach (var source in Directory.EnumerateFiles(sourceDir, "*.xresources", SearchOption.TopDirectoryOnly))
                {
                    var name = Path.GetFileName(source);
                    var destination = Path.Combine(options.SchemesDirectory, name);
                    if (File.Exists(destination)) continue;
                    File.Copy(source, destination);
                    files++;
                }
            }
        }
        return new MottyImportResult(importedHosts, importedSnippets, importedHighlights, skipped, files,
            preview with { Warnings = warnings });
    }

    private static List<RawRecord> ReadRecords(string mottyDataDirectory)
    {
        if (string.IsNullOrWhiteSpace(mottyDataDirectory) || !Directory.Exists(mottyDataDirectory))
            throw new MottyImportException(Localization.TCurrent("i18n.sync.motty.dir_missing"));
        var dbPath = Path.Combine(mottyDataDirectory, "config.db");
        if (!File.Exists(dbPath)) throw new MottyImportException(Localization.TCurrent("i18n.sync.motty.db_missing"));
        try
        {
            var builder = new SqliteConnectionStringBuilder
            {
                DataSource = dbPath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            };
            using var connection = new SqliteConnection(builder.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT kind,id,payload FROM records WHERE deleted=0";
            using var reader = command.ExecuteReader();
            var result = new List<RawRecord>();
            while (reader.Read())
            {
                var kind = reader.GetString(0);
                var id = reader.GetString(1);
                var payload = reader.IsDBNull(2) ? [] : (byte[])reader.GetValue(2);
                result.Add(new RawRecord(kind, id, payload));
            }
            return result;
        }
        catch (SqliteException ex)
        {
            throw new MottyImportException(Localization.FormatCurrent("i18n.sync.motty.db_read_failed", ex.Message), ex);
        }
    }

    private static bool TryReadData(byte[] payload, out JsonElement data)
    {
        data = default;
        try
        {
            using var document = JsonDocument.Parse(payload);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return false;
            if (document.RootElement.TryGetProperty("d", out var inner) && inner.ValueKind == JsonValueKind.Object)
            {
                data = inner.Clone();
                return true;
            }
            data = document.RootElement.Clone();
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static Host? MapHost(string id, JsonElement data, List<string> warnings)
    {
        var protocolText = GetString(data, "protocol");
        var terminal = GetString(data, "terminal");
        HostProtocol protocol;
        if (string.Equals(terminal, "mosh", StringComparison.OrdinalIgnoreCase)) protocol = HostProtocol.Mosh;
        else if (string.Equals(terminal, "et", StringComparison.OrdinalIgnoreCase)) protocol = HostProtocol.Et;
        else
        {
            protocol = protocolText.ToLowerInvariant() switch
            {
                "" or "ssh" => HostProtocol.Ssh,
                "telnet" => HostProtocol.Telnet,
                "serial" => HostProtocol.Serial,
                "adb" => HostProtocol.Adb,
                "vnc" => HostProtocol.Vnc,
                "rdp" => HostProtocol.Rdp,
                "spice" => HostProtocol.Spice,
                _ => HostProtocol.Ssh,
            };
            if (protocolText is "wsl" or "web")
            {
                warnings.Add(Localization.FormatCurrent("i18n.sync.motty.unsupported_protocol", protocolText, id));
                return null;
            }
        }
        var address = GetString(data, "address");
        if (string.IsNullOrWhiteSpace(address)) return null;
        var port = GetInt(data, "port");
        if (port <= 0) port = HostDefaults.DefaultPort(protocol);
        var user = GetString(data, "user");
        var auth = GetString(data, "authentication").ToLowerInvariant() switch
        {
            "password" => HostAuthMethod.Password,
            "key" => HostAuthMethod.PrivateKey,
            "agent" => HostAuthMethod.Agent,
            "kerberos" => HostAuthMethod.KerberosGssapi,
            _ => HostAuthMethod.Auto,
        };
        var tags = new List<string>();
        if (data.TryGetProperty("tags", out var tagsElement) && tagsElement.ValueKind == JsonValueKind.Array)
            foreach (var tag in tagsElement.EnumerateArray())
                if (tag.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(tag.GetString()))
                    tags.Add(tag.GetString()!);
        var host = new Host
        {
            Id = string.IsNullOrWhiteSpace(id) ? HostId.Create(protocol, address, port, user) : id,
            Label = GetString(data, "label") is { Length: > 0 } label ? label : address,
            Protocol = protocol,
            Address = address,
            Port = port,
            User = user,
            Group = GetString(data, "group"),
            Tags = tags,
            Notes = GetString(data, "notes"),
            Color = NullIfEmpty(GetString(data, "color")),
            Icon = NullIfEmpty(GetString(data, "icon")),
            AuthMethod = auth,
            Encoding = NullIfEmpty(GetString(data, "encoding")),
            LoginCommand = NullIfEmpty(GetString(data, "login_command")),
            X11Forwarding = GetBool(data, "forward_x11"),
            AgentForwarding = GetBool(data, "agent_forward"),
            IdentitiesOnly = data.TryGetProperty("identities_only", out _) ? GetBool(data, "identities_only") : null,
        };
        var errors = HostValidator.Validate(HostValidator.Normalize(host));
        if (errors.Count > 0)
        {
            warnings.Add(Localization.FormatCurrent("i18n.sync.motty.invalid_host", id, string.Join("; ", errors)));
            return null;
        }
        return HostValidator.Normalize(host);
    }

    private static Snippet? MapSnippet(string id, JsonElement data, List<string> warnings)
    {
        var name = GetString(data, "name");
        var command = GetString(data, "command");
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(command))
        {
            warnings.Add(Localization.FormatCurrent("i18n.sync.motty.snippet_missing_fields", id));
            return null;
        }
        var sendEnter = !data.TryGetProperty("run", out var run) || (run.ValueKind == JsonValueKind.True);
        var snippet = new Snippet
        {
            Id = string.IsNullOrWhiteSpace(id) ? SnippetValidator.NewId() : id,
            Name = name,
            Command = command,
            Group = GetString(data, "group"),
            Icon = NullIfEmpty(GetString(data, "icon")),
            Shortcut = NullIfEmpty(GetString(data, "shortcut")),
            SendEnter = sendEnter,
        };
        var errors = SnippetValidator.Validate(SnippetValidator.Normalize(snippet));
        if (errors.Count > 0)
        {
            warnings.Add(Localization.FormatCurrent("i18n.sync.motty.invalid_snippet", id, string.Join("; ", errors)));
            return null;
        }
        return SnippetValidator.Normalize(snippet);
    }

    private static HighlightRule? MapHighlight(string id, JsonElement data, List<string> warnings)
    {
        var pattern = GetString(data, "pattern");
        if (string.IsNullOrWhiteSpace(pattern))
        {
            warnings.Add(Localization.FormatCurrent("i18n.sync.motty.highlight_missing_pattern", id));
            return null;
        }
        var color = GetString(data, "color");
        if (!HighlightColor.IsValidColor(color)) color = "yellow";
        var rule = new HighlightRule
        {
            Id = string.IsNullOrWhiteSpace(id) ? HighlightValidator.NewId() : id,
            Name = GetString(data, "name") is { Length: > 0 } name ? name : pattern,
            Pattern = pattern,
            IsRegex = GetBool(data, "regex"),
            CaseSensitive = GetBool(data, "case_sensitive"),
            Color = color,
            Enabled = !GetBool(data, "off"),
            Priority = GetInt(data, "order"),
        };
        var errors = HighlightValidator.Validate(HighlightValidator.Normalize(rule));
        if (errors.Count > 0)
        {
            warnings.Add(Localization.FormatCurrent("i18n.sync.motty.invalid_highlight", id, string.Join("; ", errors)));
            return null;
        }
        return HighlightValidator.Normalize(rule);
    }

    private static void MergeKnownHosts(string source, string destination)
    {
        var existing = File.Exists(destination) ? File.ReadAllText(destination) : string.Empty;
        var existingLines = existing.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')).ToHashSet(StringComparer.Ordinal);
        var additions = File.ReadAllLines(source)
            .Where(line => !string.IsNullOrWhiteSpace(line) && !existingLines.Contains(line.TrimEnd('\r')))
            .ToList();
        if (additions.Count == 0) return;
        var builder = new StringBuilder(existing);
        if (builder.Length > 0 && builder[^1] != '\n') builder.Append('\n');
        foreach (var line in additions) builder.Append(line).Append('\n');
        var full = Path.GetFullPath(destination);
        var dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var temp = full + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temp, builder.ToString(), new UTF8Encoding(false));
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.Move(temp, full, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    private static string GetString(JsonElement data, string name) =>
        data.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : string.Empty;

    private static int GetInt(JsonElement data, string name) =>
        data.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : 0;

    private static bool GetBool(JsonElement data, string name) =>
        data.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static string? NullIfEmpty(string value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
