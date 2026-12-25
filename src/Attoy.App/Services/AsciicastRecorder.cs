using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Attoy.App.Services;

/// <summary>Writes an asciicast v2 JSONL recording (.cast) with output events only.</summary>
public sealed class AsciicastRecorder : IDisposable
{
    private readonly object _sync = new();
    private readonly StreamWriter _writer;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private bool _disposed;

    public string FilePath { get; }

    public AsciicastRecorder(string path, int width, int height, string? title = null)
    {
        FilePath = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        _writer = new StreamWriter(new FileStream(FilePath, FileMode.Create, FileAccess.Write, FileShare.Read), new UTF8Encoding(false));
        var header = new Dictionary<string, object?>
        {
            ["version"] = 2,
            ["width"] = Math.Max(1, width),
            ["height"] = Math.Max(1, height),
            ["timestamp"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            ["title"] = title ?? string.Empty,
        };
        _writer.WriteLine(JsonSerializer.Serialize(header, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        _writer.Flush();
    }

    public void WriteOutput(ReadOnlySpan<byte> chunk)
    {
        if (chunk.Length == 0) return;
        var text = Encoding.UTF8.GetString(chunk);
        if (text.Length == 0) return;
        lock (_sync)
        {
            if (_disposed) return;
            WriteEvent("o", text);
        }
    }

    public void WriteResize(int columns, int rows)
    {
        lock (_sync)
        {
            if (_disposed) return;
            WriteEvent("r", $"{Math.Max(1, columns)}x{Math.Max(1, rows)}");
        }
    }

    private void WriteEvent(string type, string data)
    {
        try
        {
            var seconds = _clock.Elapsed.TotalSeconds;
            var line = JsonSerializer.Serialize(new object[] { Math.Round(seconds, 4), type, data },
                new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            _writer.WriteLine(line);
            _writer.Flush();
        }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            try { _writer.Dispose(); } catch (Exception) { }
        }
    }
}

public sealed record AsciicastEvent(double Time, string Type, string Data);

public sealed record AsciicastRecording(int Width, int Height, string Title, double Timestamp, IReadOnlyList<AsciicastEvent> Events)
{
    public double Duration => Events.Count == 0 ? 0 : Events[^1].Time;
    public string Summary => $"{(string.IsNullOrWhiteSpace(Title) ? "未命名录制" : Title)} · {Width}×{Height} · {Events.Count} 个事件 · {Duration:0.0}s";
}

public static class AsciicastPlayer
{
    public static AsciicastRecording Load(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("recording not found", path);
        var lines = File.ReadLines(path);
        using var enumerator = lines.GetEnumerator();
        if (!enumerator.MoveNext()) throw new InvalidDataException("empty recording file");
        var headerText = enumerator.Current.Trim();
        using var headerDoc = JsonDocument.Parse(headerText);
        if (headerDoc.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidDataException("invalid asciicast header");
        var root = headerDoc.RootElement;
        var version = root.TryGetProperty("version", out var v) && v.TryGetInt32(out var ver) ? ver : 0;
        if (version != 2) throw new InvalidDataException($"unsupported asciicast version: {version}");
        var width = root.TryGetProperty("width", out var w) && w.TryGetInt32(out var wi) ? Math.Clamp(wi, 1, 1000) : 80;
        var height = root.TryGetProperty("height", out var h) && h.TryGetInt32(out var hi) ? Math.Clamp(hi, 1, 1000) : 24;
        var title = root.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() ?? string.Empty : string.Empty;
        var timestamp = root.TryGetProperty("timestamp", out var ts) && ts.ValueKind == JsonValueKind.Number ? ts.GetDouble() : 0;
        var events = new List<AsciicastEvent>();
        while (enumerator.MoveNext())
        {
            var line = enumerator.Current.Trim();
            if (line.Length == 0) continue;
            try
            {
                using var doc = JsonDocument.Parse(line);
                if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() < 3) continue;
                var time = doc.RootElement[0].GetDouble();
                var type = doc.RootElement[1].GetString() ?? string.Empty;
                var data = doc.RootElement[2].GetString() ?? string.Empty;
                if (type is "o" or "r") events.Add(new AsciicastEvent(Math.Max(0, time), type, data));
            }
            catch (JsonException) { /* ignore malformed event lines */ }
        }
        events.Sort((a, b) => a.Time.CompareTo(b.Time));
        return new AsciicastRecording(width, height, title, timestamp, events);
    }
}
