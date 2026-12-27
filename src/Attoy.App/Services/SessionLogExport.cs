using System.Text;
using System.Text.Json;
using Attoy.Core.Logging;

namespace Attoy.App.Services;

/// <summary>Serializes local session-log metadata (and optionally captured inputs) to CSV/JSON.</summary>
public static class SessionLogExport
{
    public static string ExportCsv(IReadOnlyList<SessionLogEntry> entries)
    {
        var builder = new StringBuilder();
        builder.Append("id,kind,hostId,label,address,user,protocol,startedAt,endedAt,durationMs,closeReason,inputCount\n");
        foreach (var entry in entries)
        {
            builder.Append(string.Join(',', new[]
            {
                Csv(entry.Id), Csv(entry.Kind), Csv(entry.HostId), Csv(entry.Label), Csv(entry.Address),
                Csv(entry.User), Csv(entry.Protocol), Csv(entry.StartedAt.ToString("O")),
                Csv(entry.EndedAt?.ToString("O")), Csv(entry.DurationMs.ToString()),
                Csv(entry.CloseReason), Csv(entry.InputCount.ToString()),
            })).Append('\n');
        }
        return builder.ToString();
    }

    private static string Csv(string? value)
    {
        value ??= string.Empty;
        return value.Contains(',') || value.Contains('"') || value.Contains('\n') || value.Contains('\r')
            ? "\"" + value.Replace("\"", "\"\"") + "\""
            : value;
    }

    public static string ExportJson(IReadOnlyList<SessionLogEntry> entries,
        Func<string, IReadOnlyList<SessionLogInput>>? inputLoader = null)
    {
        var payload = entries.Select(entry => new
        {
            id = entry.Id,
            kind = entry.Kind,
            hostId = entry.HostId,
            label = entry.Label,
            address = entry.Address,
            user = entry.User,
            protocol = entry.Protocol,
            startedAt = entry.StartedAt,
            endedAt = entry.EndedAt,
            durationMs = entry.DurationMs,
            closeReason = entry.CloseReason,
            inputCount = entry.InputCount,
            inputs = inputLoader?.Invoke(entry.Id).Select(input => new
            {
                timestamp = input.Timestamp,
                text = input.Text,
            }).ToList(),
        }).ToList();
        return JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
    }
}
