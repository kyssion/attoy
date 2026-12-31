using Attoy.Core.Json;
using Attoy.Core.I18n;
using Attoy.Core.Records;

namespace Attoy.Sync;

public sealed record BackupOptions
{
    public bool IncludeLocal { get; init; }
    public string? KnownHostsPath { get; init; }
    public string? SchemesDirectory { get; init; }
    public BackupKdfOptions Kdf { get; init; } = new();
}

public sealed record BackupRestoreOptions
{
    public bool RestoreFiles { get; init; } = true;
    public string? KnownHostsPath { get; init; }
    public string? SchemesDirectory { get; init; }
}

public sealed class BackupRecord
{
    public string Kind { get; set; } = string.Empty;
    public string Id { get; set; } = string.Empty;
    public string Stamp { get; set; } = string.Empty;
    public bool Deleted { get; set; }
    public byte[]? Payload { get; set; }
}

public sealed class BackupFiles
{
    public byte[]? KnownHosts { get; set; }
    public Dictionary<string, byte[]>? Schemes { get; set; }
}

public sealed class BackupPayload
{
    public int Format { get; set; } = 1;
    public int SchemaVersion { get; set; } = 1;
    public string CreatedAt { get; set; } = string.Empty;
    public string CreatedByDevice { get; set; } = string.Empty;
    public string AppVersion { get; set; } = string.Empty;
    public bool IncludeSecrets { get; set; }
    public List<BackupRecord> Records { get; set; } = [];
    public Dictionary<string, string>? Local { get; set; }
    public BackupFiles? Files { get; set; }
}

public sealed record BackupPreview(
    DateTimeOffset CreatedAt,
    int RecordCount,
    int LiveCount,
    int TombstoneCount,
    IReadOnlyDictionary<string, int> Kinds,
    bool HasKnownHosts,
    int SchemeCount);

public sealed record BackupArchive(BackupPayload Payload, BackupPreview Preview);

public sealed record BackupImportResult(int Applied, int FilesRestored, BackupPreview Preview);

/// <summary>
/// Encrypted .attoybak export/import. See docs/adr/ADR-001-attoybak-backup-format.md.
/// </summary>
public sealed class BackupService
{
    public const string Format = "attoybak";
    public const int PayloadFormat = 1;
    public const int PayloadSchemaVersion = 1;
    public const int MaxRecords = 100_000;
    public const int MaxFileBytes = 16 * 1024 * 1024;

    public static byte[] Export(IRecordStore store, string password, BackupOptions? options = null,
        DateTimeOffset? now = null, string? appVersion = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        options ??= new BackupOptions();
        var created = now ?? DateTimeOffset.UtcNow;
        var records = store.Records();
        if (records.Count > MaxRecords) throw new BackupException(Localization.FormatCurrent("i18n.sync.backup.records_too_many", MaxRecords));
        var payload = new BackupPayload
        {
            Format = PayloadFormat,
            SchemaVersion = PayloadSchemaVersion,
            CreatedAt = created.ToString("O"),
            CreatedByDevice = store.Device,
            AppVersion = appVersion ?? typeof(BackupService).Assembly.GetName().Version?.ToString() ?? "unknown",
            IncludeSecrets = false,
            Records = records.Select(r => new BackupRecord
            {
                Kind = r.Kind,
                Id = r.Id,
                Stamp = r.Stamp.Value,
                Deleted = r.Deleted,
                Payload = r.Deleted ? null : r.Payload,
            }).ToList(),
        };
        if (options.IncludeLocal)
        {
            var local = store.Load().Local;
            payload.Local = local
                .Where(pair => !string.Equals(pair.Key, "session_state", StringComparison.Ordinal) &&
                               !pair.Key.StartsWith("note_link:", StringComparison.Ordinal) &&
                               !pair.Key.StartsWith("note_draft:", StringComparison.Ordinal))
                .ToDictionary(pair => pair.Key, pair => Convert.ToBase64String(pair.Value), StringComparer.Ordinal);
        }
        payload.Files = ReadFiles(options);
        var json = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(payload, AttoyJson.Options);
        return EnvelopeCodec.Encrypt(json, password, Format, options.Kdf, created, payload.AppVersion);
    }

    public static BackupArchive Read(byte[] envelopeBytes, string password)
    {
        var plaintext = EnvelopeCodec.Decrypt(envelopeBytes, password, Format);
        var payload = ParsePayload(plaintext);
        return new BackupArchive(payload, BuildPreview(payload));
    }

    public static BackupPayload ParsePayload(byte[] plaintext)
    {
        BackupPayload? payload;
        try
        {
            payload = System.Text.Json.JsonSerializer.Deserialize<BackupPayload>(plaintext, AttoyJson.Options);
        }
        catch (System.Text.Json.JsonException ex)
        {
            throw new BackupException(Localization.TCurrent("i18n.sync.backup.payload_invalid_json"), ex);
        }
        if (payload is null) throw new BackupException(Localization.TCurrent("i18n.sync.backup.payload_empty"));
        ValidatePayload(payload);
        return payload;
    }

    public static byte[] SerializePayload(BackupPayload payload)
    {
        ValidatePayload(payload);
        return System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(payload, AttoyJson.Options);
    }

    public static BackupImportResult Import(IRecordStore store, byte[] envelopeBytes, string password,
        BackupRestoreOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        options ??= new BackupRestoreOptions();
        var archive = Read(envelopeBytes, password);
        var records = archive.Payload.Records.Select(r => new Record
        {
            Kind = r.Kind,
            Id = r.Id,
            Stamp = new Stamp(r.Stamp),
            Deleted = r.Deleted,
            Payload = r.Deleted ? null : r.Payload,
        }).ToList();
        var applied = store.RestoreRecords(records);
        var files = 0;
        if (options.RestoreFiles && archive.Payload.Files is { } filesPayload)
        {
            if (filesPayload.KnownHosts is { Length: > 0 } knownHosts && !string.IsNullOrWhiteSpace(options.KnownHostsPath))
            {
                WriteAtomic(options.KnownHostsPath, knownHosts, privateFile: true);
                files++;
            }
            if (filesPayload.Schemes is { Count: > 0 } schemes && !string.IsNullOrWhiteSpace(options.SchemesDirectory))
            {
                Directory.CreateDirectory(options.SchemesDirectory);
                foreach (var (name, bytes) in schemes)
                {
                    var safeName = Path.GetFileName(name);
                    if (string.IsNullOrWhiteSpace(safeName) || safeName != name || safeName.Contains("..", StringComparison.Ordinal))
                        throw new BackupException(Localization.FormatCurrent("i18n.sync.backup.scheme_name_invalid", name));
                    WriteAtomic(Path.Combine(options.SchemesDirectory, safeName), bytes, privateFile: false);
                    files++;
                }
            }
        }
        return new BackupImportResult(applied, files, archive.Preview);
    }

    public static void ExportToFile(IRecordStore store, string path, string password, BackupOptions? options = null,
        DateTimeOffset? now = null, string? appVersion = null)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("path is required", nameof(path));
        var bytes = Export(store, password, options, now, appVersion);
        WriteAtomic(path, bytes, privateFile: true);
    }

    public static BackupImportResult ImportFromFile(IRecordStore store, string path, string password,
        BackupRestoreOptions? options = null)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("path is required", nameof(path));
        if (!File.Exists(path)) throw new BackupException(Localization.TCurrent("i18n.sync.backup.file_not_found"));
        return Import(store, File.ReadAllBytes(path), password, options);
    }

    private static BackupFiles? ReadFiles(BackupOptions options)
    {
        var files = new BackupFiles();
        if (!string.IsNullOrWhiteSpace(options.KnownHostsPath) && File.Exists(options.KnownHostsPath))
        {
            var info = new FileInfo(options.KnownHostsPath);
            if (info.Length > MaxFileBytes) throw new BackupException(Localization.TCurrent("i18n.sync.backup.known_hosts_too_large"));
            files.KnownHosts = File.ReadAllBytes(options.KnownHostsPath);
        }
        if (!string.IsNullOrWhiteSpace(options.SchemesDirectory) && Directory.Exists(options.SchemesDirectory))
        {
            var schemes = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            foreach (var file in Directory.EnumerateFiles(options.SchemesDirectory, "*.xresources", SearchOption.TopDirectoryOnly))
            {
                var info = new FileInfo(file);
                if (info.Length > MaxFileBytes) throw new BackupException(Localization.FormatCurrent("i18n.sync.backup.scheme_too_large", info.Name));
                schemes[info.Name] = File.ReadAllBytes(file);
                if (schemes.Count > 1000) throw new BackupException(Localization.TCurrent("i18n.sync.backup.too_many_schemes"));
            }
            if (schemes.Count > 0) files.Schemes = schemes;
        }
        return files.KnownHosts is null && files.Schemes is null ? null : files;
    }

    private static void ValidatePayload(BackupPayload payload)
    {
        if (payload.Format != PayloadFormat) throw new BackupException(Localization.FormatCurrent("i18n.sync.backup.unsupported_payload_format", payload.Format));
        if (payload.SchemaVersion != PayloadSchemaVersion)
            throw new BackupException(Localization.FormatCurrent("i18n.sync.backup.unsupported_payload_version", payload.SchemaVersion));
        if (payload.Records.Count > MaxRecords) throw new BackupException(Localization.FormatCurrent("i18n.sync.backup.too_many_records", MaxRecords));
        foreach (var record in payload.Records)
        {
            if (!ConfigLimits.ValidName(record.Kind) || !ConfigLimits.ValidName(record.Id))
                throw new BackupException(Localization.TCurrent("i18n.sync.backup.invalid_record_name"));
            if (!Stamp.TryParse(record.Stamp, out _))
                throw new BackupException(Localization.FormatCurrent("i18n.sync.backup.invalid_record_stamp", record.Kind, record.Id));
            if (record.Deleted)
            {
                if (record.Payload is { Length: > 0 })
                    throw new BackupException(Localization.FormatCurrent("i18n.sync.backup.deleted_record_has_payload", record.Kind, record.Id));
            }
            else
            {
                if (record.Payload is null || record.Payload.Length > ConfigLimits.MaxPayload ||
                    !ConfigLimits.IsValidJson(record.Payload))
                    throw new BackupException(Localization.FormatCurrent("i18n.sync.backup.invalid_record_payload", record.Kind, record.Id));
            }
        }
        if (payload.Local is not null)
        {
            foreach (var key in payload.Local.Keys)
                if (!ConfigLimits.ValidName(key)) throw new BackupException(Localization.TCurrent("i18n.sync.backup.invalid_local_key"));
        }
        if (payload.Files is { } files)
        {
            if (files.KnownHosts is { Length: > MaxFileBytes }) throw new BackupException(Localization.TCurrent("i18n.sync.backup.embedded_known_hosts_too_large"));
            if (files.Schemes is not null)
            {
                if (files.Schemes.Count > 1000) throw new BackupException(Localization.TCurrent("i18n.sync.backup.embedded_too_many_schemes"));
                foreach (var (name, bytes) in files.Schemes)
                {
                    if (string.IsNullOrWhiteSpace(name) || Path.GetFileName(name) != name || name.Contains("..", StringComparison.Ordinal))
                        throw new BackupException(Localization.FormatCurrent("i18n.sync.backup.scheme_name_invalid", name));
                    if (bytes.Length > MaxFileBytes) throw new BackupException(Localization.FormatCurrent("i18n.sync.backup.embedded_scheme_too_large", name));
                }
            }
        }
    }

    private static BackupPreview BuildPreview(BackupPayload payload)
    {
        var kinds = payload.Records
            .GroupBy(r => r.Kind, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var tombstones = payload.Records.Count(r => r.Deleted);
        return new BackupPreview(
            DateTimeOffset.TryParse(payload.CreatedAt, out var created) ? created : DateTimeOffset.MinValue,
            payload.Records.Count,
            payload.Records.Count - tombstones,
            tombstones,
            kinds,
            payload.Files?.KnownHosts is { Length: > 0 },
            payload.Files?.Schemes?.Count ?? 0);
    }

    private static void WriteAtomic(string path, byte[] bytes, bool privateFile)
    {
        var full = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var temp = full + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(temp, bytes);
            if (privateFile && !OperatingSystem.IsWindows())
                File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.Move(temp, full, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}
