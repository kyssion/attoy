using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Attoy.App.Services;

public interface ITerminalRecorder : IDisposable
{
    string FilePath { get; }
    void WriteOutput(ReadOnlySpan<byte> chunk);
    void WriteResize(int columns, int rows);
}

/// <summary>Writes an asciicast v2 JSONL recording (.cast) with output events only.</summary>
public sealed class AsciicastRecorder : ITerminalRecorder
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

/// <summary>Writes Motty legacy GOPREC binary recordings (.mottyrec): 16-byte header + event headers.</summary>
public sealed class MottyrecRecorder : ITerminalRecorder
{
    private static readonly byte[] Magic = "GOPREC\r\n"u8.ToArray();
    private readonly object _sync = new();
    private readonly FileStream _stream;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private uint _count;
    private bool _disposed;

    public string FilePath { get; }

    public MottyrecRecorder(string path, int width = 80, int height = 24)
    {
        FilePath = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        _stream = new FileStream(FilePath, FileMode.Create, FileAccess.ReadWrite, FileShare.Read);
        _stream.Write(Magic);
        WriteUInt16(1);
        WriteUInt16(0);
        WriteUInt32(0);
        _stream.Flush();
    }

    public void WriteOutput(ReadOnlySpan<byte> chunk)
    {
        if (chunk.Length == 0) return;
        for (var offset = 0; offset < chunk.Length; offset += 64 * 1024)
        {
            var length = Math.Min(64 * 1024, chunk.Length - offset);
            WriteEvent(2, chunk.Slice(offset, length));
        }
    }

    public void WriteInput(ReadOnlySpan<byte> chunk)
    {
        if (chunk.Length == 0) return;
        WriteEvent(1, chunk.Length > 64 * 1024 ? chunk[..(64 * 1024)] : chunk);
    }

    public void WriteResize(int columns, int rows) { }

    private void WriteEvent(byte direction, ReadOnlySpan<byte> payload)
    {
        lock (_sync)
        {
            if (_disposed) return;
            try
            {
                var micros = (ulong)Math.Round(_clock.Elapsed.TotalMilliseconds * 1000.0);
                Span<byte> header = stackalloc byte[16];
                BitConverter.TryWriteBytes(header[..8], micros);
                header[8] = direction;
                header[9] = header[10] = header[11] = 0;
                BitConverter.TryWriteBytes(header[12..16], (uint)payload.Length);
                _stream.Write(header);
                _stream.Write(payload);
                _count++;
                _stream.Flush();
            }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
        }
    }

    private void WriteUInt16(ushort value)
    {
        Span<byte> buffer = stackalloc byte[2];
        BitConverter.TryWriteBytes(buffer, value);
        _stream.Write(buffer);
    }

    private void WriteUInt32(uint value)
    {
        Span<byte> buffer = stackalloc byte[4];
        BitConverter.TryWriteBytes(buffer, value);
        _stream.Write(buffer);
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                _stream.Flush();
                _stream.Seek(12, SeekOrigin.Begin);
                WriteUInt32(_count);
                _stream.Flush();
                _stream.Dispose();
            }
            catch (Exception) { }
        }
    }
}

public sealed record AsciicastEvent(double Time, string Type, string Data);

public sealed record AsciicastRecording(int Width, int Height, string Title, double Timestamp, IReadOnlyList<AsciicastEvent> Events)
{
    public double Duration => Events.Count == 0 ? 0 : Events[^1].Time;
    public string Summary => Localization.FormatCurrent("i18n.service.asciicast.summary", string.IsNullOrWhiteSpace(Title) ? Localization.TCurrent("i18n.service.asciicast.unnamed") : Title, Width, Height, Events.Count, Duration);
}

public static class AsciicastPlayer
{
    private static readonly byte[] LegacyMagic = "GOPREC\r\n"u8.ToArray();
    public const long MaxFileBytes = 64L * 1024 * 1024;
    public const int MaxEvents = 1_000_000;

    public static AsciicastRecording Load(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("recording not found", path);
        var info = new FileInfo(path);
        if (info.Length > MaxFileBytes) throw new InvalidDataException(Localization.TCurrent("i18n.service.asciicast.file_too_large"));
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length >= LegacyMagic.Length && bytes.AsSpan(0, LegacyMagic.Length).SequenceEqual(LegacyMagic))
            return LoadLegacy(bytes);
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

    private static AsciicastRecording LoadLegacy(byte[] data)
    {
        if (data.Length < 16) throw new InvalidDataException(Localization.TCurrent("i18n.service.asciicast.header_incomplete"));
        var version = BitConverter.ToUInt16(data, 8);
        if (version != 1) throw new InvalidDataException(Localization.FormatCurrent("i18n.service.asciicast.unsupported_version", version));
        var flags = BitConverter.ToUInt16(data, 10);
        if ((flags & ~1) != 0) throw new InvalidDataException(Localization.TCurrent("i18n.service.asciicast.unsupported_flags"));
        var count = BitConverter.ToUInt32(data, 12);
        if (count > MaxEvents) throw new InvalidDataException(Localization.TCurrent("i18n.service.asciicast.too_many_events"));
        var events = new List<AsciicastEvent>();
        var offset = 16;
        long payloadBytes = 0;
        var previousAt = 0UL;
        for (var index = 0; index < count; index++)
        {
            if (data.Length - offset < 16) throw new InvalidDataException(Localization.TCurrent("i18n.service.asciicast.event_header_truncated"));
            var atMicros = BitConverter.ToUInt64(data, offset);
            if (atMicros < previousAt) throw new InvalidDataException(Localization.TCurrent("i18n.service.asciicast.timestamp_not_monotonic"));
            previousAt = atMicros;
            var direction = data[offset + 8];
            if (direction is not (1 or 2)) throw new InvalidDataException(Localization.TCurrent("i18n.service.asciicast.invalid_direction"));
            if (data[offset + 9] != 0 || data[offset + 10] != 0 || data[offset + 11] != 0) throw new InvalidDataException(Localization.TCurrent("i18n.service.asciicast.reserved_bytes_nonzero"));
            var length = BitConverter.ToUInt32(data, offset + 12);
            offset += 16;
            if (length > 64 * 1024 || length > (uint)(data.Length - offset)) throw new InvalidDataException(Localization.TCurrent("i18n.service.asciicast.invalid_payload_length"));
            if (payloadBytes + length > 64 * 1024 * 1024) throw new InvalidDataException(Localization.TCurrent("i18n.service.asciicast.payload_too_large"));
            payloadBytes += length;
            var text = System.Text.Encoding.UTF8.GetString(data, offset, (int)length);
            offset += (int)length;
            events.Add(new AsciicastEvent(atMicros / 1_000_000.0, direction == 1 ? "i" : "o", text));
        }
        if (offset != data.Length) throw new InvalidDataException(Localization.TCurrent("i18n.service.asciicast.trailing_data"));
        return new AsciicastRecording(80, 24, (flags & 1) != 0 ? Localization.TCurrent("i18n.service.asciicast.truncated_label") : "mottyrec", 0, events);
    }
}
