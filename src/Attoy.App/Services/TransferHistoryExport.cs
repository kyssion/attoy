using System.Text;
using System.Text.Json;
using Attoy.Core.Json;

namespace Attoy.App.Services;

/// <summary>Exports transfer history entries to CSV (UTF-8 BOM) or pretty JSON based on file extension.</summary>
public static class TransferHistoryExporter
{
    private static string CsvHeader => Localization.TCurrent("i18n.service.transfer_export.csv_header");

    public static string SerializeCsv(IReadOnlyList<TransferHistoryEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var builder = new StringBuilder();
        builder.Append(CsvHeader).Append("\r\n");
        foreach (var entry in entries)
        {
            builder.Append(CsvField(entry.Timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"))).Append(',')
                .Append(CsvField(entry.DirectionText)).Append(',')
                .Append(CsvField(entry.Name)).Append(',')
                .Append(CsvField(entry.StateText)).Append(',')
                .Append(CsvField(entry.SourcePath)).Append(',')
                .Append(CsvField(entry.TargetPath)).Append(',')
                .Append(entry.TotalBytes).Append(',')
                .Append(entry.IsFolder ? Localization.TCurrent("i18n.service.transfer_export.yes") : Localization.TCurrent("i18n.service.transfer_export.no")).Append(',')
                .Append(entry.FileCount).Append(',')
                .Append(entry.CompletedFiles).Append(',')
                .Append(CsvField(entry.ErrorMessage)).Append(',')
                .Append(CsvField(entry.Id)).Append("\r\n");
        }
        return builder.ToString();
    }

    public static string SerializeJson(IReadOnlyList<TransferHistoryEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var options = new JsonSerializerOptions(AttoyJson.Options) { WriteIndented = true };
        return JsonSerializer.Serialize(entries, options) + "\n";
    }

    public static async Task WriteAsync(string path, IReadOnlyList<TransferHistoryEntry> entries, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException(Localization.TCurrent("i18n.service.transfer_export.path_empty"), nameof(path));
        ArgumentNullException.ThrowIfNull(entries);
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is not (".csv" or ".json"))
            throw new ArgumentException(Localization.TCurrent("i18n.service.transfer_export.extension_unsupported"), nameof(path));
        var text = extension == ".json" ? SerializeJson(entries) : SerializeCsv(entries);
        var encoding = extension == ".csv"
            ? new UTF8Encoding(encoderShouldEmitUTF8Identifier: true)
            : new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        await File.WriteAllTextAsync(path, text, encoding, cancellationToken).ConfigureAwait(false);
    }

    private static string CsvField(string? value)
    {
        value ??= string.Empty;
        if (value.IndexOfAny([',', '"', '\r', '\n']) < 0) return value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }
}
