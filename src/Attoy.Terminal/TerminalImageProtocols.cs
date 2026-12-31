using System.IO.Compression;
using System.Text;
using Attoy.Core.I18n;

namespace Attoy.Terminal;

public sealed record TerminalInlineImage(
    string Protocol, string Format, int Width, int Height, byte[] Data,
    byte[]? Rgba = null, int Row = 0, int Column = 0, int CellsWide = 0, int CellsHigh = 0, int Id = 0,
    int SourceX = 0, int SourceY = 0, int SourceWidth = 0, int SourceHeight = 0,
    int XOffset = 0, int YOffset = 0, int ZIndex = 0, int PlacementId = 0, int ParentId = 0,
    bool RelativePlacement = false);

/// <summary>Bounded Kitty graphics / iTerm2 inline image / SIXEL decoders shared by the emulator.</summary>
public sealed class TerminalImageState
{
    public const int MaxImages = 32;
    public const int MaxImageBytes = 4 * 1024 * 1024;
    public const int MaxDimension = 2000;
    public const long MaxPixels = 16_000_000;

    private sealed class PendingKitty
    {
        public StringBuilder Base64 { get; } = new();
        public string Action = "T";
        public int Width;
        public int Height;
        public string Format = "png";
        public int Columns;
        public int Rows;
        public bool Compressed;
        public int SourceX;
        public int SourceY;
        public int SourceWidth;
        public int SourceHeight;
        public int XOffset;
        public int YOffset;
        public int ZIndex;
        public int PlacementId;
        public bool RelativePlacement;
        public int Quiet;
    }

    private readonly List<TerminalInlineImage> _images = [];
    private readonly Dictionary<int, PendingKitty> _pending = [];
    private readonly Dictionary<int, TerminalInlineImage> _stored = [];
    private readonly Queue<string> _responses = new();
    public IReadOnlyList<TerminalInlineImage> Images => _images;
    public string LastError { get; private set; } = string.Empty;

    public IReadOnlyList<string> TakeResponses()
    {
        if (_responses.Count == 0) return [];
        var list = _responses.ToList();
        _responses.Clear();
        return list;
    }

    private void Respond(int id, int quiet, string message, bool error)
    {
        if (quiet == 1 && !error) return;
        if (quiet == 2 && error) return;
        _responses.Enqueue($"\x1b_Gi={id};{message}\x1b\\");
    }

    private bool Fail(int id, int quiet, string message)
    {
        LastError = message;
        Respond(id, quiet, message, error: true);
        return false;
    }

    public bool FeedApc(string body, int row = 0, int column = 0)
    {
        if (string.IsNullOrEmpty(body) || body[0] != 'G') return false;
        var payloadStart = body.IndexOf(';');
        var control = payloadStart >= 0 ? body[1..payloadStart] : body[1..];
        var payload = payloadStart >= 0 ? body[(payloadStart + 1)..] : string.Empty;
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in control.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var pair = part.Split('=', 2);
            if (pair.Length == 2) fields[pair[0]] = pair[1];
        }
        int Get(string key, int fallback = 0) =>
            fields.TryGetValue(key, out var value) && int.TryParse(value, out var parsed) ? parsed : fallback;
        var id = Get("i", 1);
        var quiet = Get("q", 0);
        var action = fields.GetValueOrDefault("a", "T");
        var hasFormat = fields.TryGetValue("f", out var formatValue);
        var format = !hasFormat ? "png" : Get("f", 100) switch { 100 => "png", 24 => "rgb", 32 => "rgba", _ => "unknown" };
        if (hasFormat && format == "unknown") return Fail(id, quiet, Localization.TCurrent("i18n.terminal_core.image.unsupported_kitty_format"));
        var more = Get("m", 0) == 1;

        if (action == "q")
        {
            LastError = string.Empty;
            Respond(id, quiet, "OK", error: false);
            return true;
        }
        if (action is "d" or "D")
        {
            Delete(action, fields, Get, row, column);
            LastError = string.Empty;
            Respond(id, quiet, "OK", error: false);
            return true;
        }
        if (action == "p")
        {
            if (!_stored.TryGetValue(id, out var stored))
                return Fail(id, quiet, Localization.TCurrent("i18n.terminal_core.image.kitty_enoe_no_image"));
            var placementId = Get("p", 0);
            var parent = _images.LastOrDefault(image => image.Protocol == "kitty");
            var relative = Get("P", 0) == 1;
            var placementRow = relative ? Math.Max(0, (parent?.Row ?? row) + Get("V", 0)) : row;
            var placementCol = relative ? Math.Max(0, (parent?.Column ?? column) + Get("H", 0)) : column;
            var placed = stored with
            {
                Row = placementRow, Column = placementCol,
                CellsWide = fields.ContainsKey("c") ? Get("c", stored.CellsWide) : stored.CellsWide,
                CellsHigh = fields.ContainsKey("r") ? Get("r", stored.CellsHigh) : stored.CellsHigh,
                XOffset = Get("X", 0), YOffset = Get("Y", 0), ZIndex = Get("z", stored.ZIndex),
                PlacementId = placementId, ParentId = relative ? parent?.Id ?? stored.Id : 0, RelativePlacement = relative,
            };
            Add(placed);
            LastError = string.Empty;
            Respond(id, quiet, "OK", error: false);
            return true;
        }
        if (action is not ("T" or "t"))
            return Fail(id, quiet, Localization.TCurrent("i18n.terminal_core.image.unsupported_kitty_action"));

        if (fields.TryGetValue("o", out var compression) && compression.Length > 0 && compression != "z")
            return Fail(id, quiet, Localization.TCurrent("i18n.terminal_core.image.unsupported_kitty_compression"));
        if (!_pending.TryGetValue(id, out var pending))
        {
            pending = new PendingKitty { Action = action, Quiet = quiet };
            _pending[id] = pending;
        }
        if (hasFormat) pending.Format = format;
        if (fields.TryGetValue("o", out compression) && compression == "z") pending.Compressed = true;
        if (fields.ContainsKey("a")) pending.Action = action;
        if (fields.ContainsKey("q")) pending.Quiet = quiet;
        if (fields.ContainsKey("s")) pending.Width = Get("s", pending.Width);
        if (fields.ContainsKey("v")) pending.Height = Get("v", pending.Height);
        if (fields.ContainsKey("c")) pending.Columns = Get("c", pending.Columns);
        if (fields.ContainsKey("r")) pending.Rows = Get("r", pending.Rows);
        if (fields.ContainsKey("x")) pending.SourceX = Math.Max(0, Get("x", pending.SourceX));
        if (fields.ContainsKey("y")) pending.SourceY = Math.Max(0, Get("y", pending.SourceY));
        if (fields.ContainsKey("w")) pending.SourceWidth = Math.Max(0, Get("w", pending.SourceWidth));
        if (fields.ContainsKey("h")) pending.SourceHeight = Math.Max(0, Get("h", pending.SourceHeight));
        if (fields.ContainsKey("X")) pending.XOffset = Get("X", pending.XOffset);
        if (fields.ContainsKey("Y")) pending.YOffset = Get("Y", pending.YOffset);
        if (fields.ContainsKey("z")) pending.ZIndex = Get("z", pending.ZIndex);
        if (fields.ContainsKey("p")) pending.PlacementId = Get("p", pending.PlacementId);
        if (fields.ContainsKey("P")) pending.RelativePlacement = Get("P", 0) == 1;
        if (pending.Base64.Length + payload.Length > MaxImageBytes * 2)
        {
            _pending.Remove(id);
            return Fail(id, pending.Quiet, Localization.TCurrent("i18n.terminal_core.image.kitty_image_too_large"));
        }
        pending.Base64.Append(payload);
        if (more) return true;
        _pending.Remove(id);
        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(pending.Base64.ToString());
            if (pending.Compressed)
            {
                using var input = new MemoryStream(bytes);
                using var zlib = new ZLibStream(input, CompressionMode.Decompress);
                using var output = new MemoryStream();
                var buffer = new byte[8192];
                while (true)
                {
                    var read = zlib.Read(buffer, 0, buffer.Length);
                    if (read <= 0) break;
                    if (output.Length + read > MaxImageBytes)
                        return Fail(id, pending.Quiet, Localization.TCurrent("i18n.terminal_core.image.image_too_large"));
                    output.Write(buffer, 0, read);
                }
                bytes = output.ToArray();
            }
        }
        catch (Exception ex) when (ex is FormatException or InvalidDataException or IOException)
        {
            return Fail(id, pending.Quiet, ex is FormatException
                ? Localization.TCurrent("i18n.terminal_core.image.invalid_base64")
                : Localization.TCurrent("i18n.terminal_core.image.kitty_zlib_decompress_failed"));
        }
        if (bytes.Length > MaxImageBytes) return Fail(id, pending.Quiet, Localization.TCurrent("i18n.terminal_core.image.image_too_large"));
        var width = pending.Width;
        var height = pending.Height;
        byte[]? rgba = null;
        if (pending.Format is "rgb" or "rgba")
        {
            var channels = pending.Format == "rgba" ? 4 : 3;
            if (width <= 0 || height <= 0 || (long)width * height * channels != bytes.Length)
                return Fail(id, pending.Quiet, Localization.TCurrent("i18n.terminal_core.image.rgb_dimension_mismatch"));
            rgba = new byte[(long)width * height * 4];
            var src = 0; var dst = 0;
            if (channels == 4) Buffer.BlockCopy(bytes, 0, rgba, 0, bytes.Length);
            else
            {
                for (var i = 0; i < width * height; i++)
                {
                    rgba[dst++] = bytes[src++]; rgba[dst++] = bytes[src++]; rgba[dst++] = bytes[src++]; rgba[dst++] = 255;
                }
            }
        }
        if (width > MaxDimension || height > MaxDimension || (long)Math.Max(1, width) * Math.Max(1, height) > MaxPixels)
            return Fail(id, pending.Quiet, Localization.TCurrent("i18n.terminal_core.image.pixel_limit_exceeded"));
        var image = new TerminalInlineImage("kitty", pending.Format, width, height, bytes, Rgba: rgba,
            Row: row, Column: column, CellsWide: pending.Columns, CellsHigh: pending.Rows, Id: id,
            SourceX: pending.SourceX, SourceY: pending.SourceY, SourceWidth: pending.SourceWidth, SourceHeight: pending.SourceHeight,
            XOffset: pending.XOffset, YOffset: pending.YOffset, ZIndex: pending.ZIndex, PlacementId: pending.PlacementId,
            ParentId: 0, RelativePlacement: pending.RelativePlacement);
        Store(id, image);
        if (pending.Action == "T") Add(image);
        LastError = string.Empty;
        Respond(id, pending.Quiet, "OK", error: false);
        return true;
    }

    private void Store(int id, TerminalInlineImage image)
    {
        if (id > 0)
        {
            _stored[id] = image;
            while (_stored.Count > MaxImages)
            {
                var oldest = _stored.Keys.First();
                _stored.Remove(oldest);
            }
        }
    }

    private void Delete(string action, Dictionary<string, string> fields, Func<string, int, int> get, int row, int column)
    {
        var selector = fields.GetValueOrDefault("d", string.Empty);
        if (action == "D" || selector == "a" || (!fields.ContainsKey("d") && get("i", 0) == 0 && action == "D"))
        {
            _images.RemoveAll(image => image.Protocol == "kitty");
            return;
        }
        if (selector == "I")
        {
            var imageId = get("i", 0);
            _stored.Remove(imageId);
            _images.RemoveAll(image => image.Protocol == "kitty" && (imageId == 0 || image.Id == imageId));
            return;
        }
        if (selector == "p")
        {
            var placementId = get("p", 0);
            _images.RemoveAll(image => image.Protocol == "kitty" && image.PlacementId == placementId);
            return;
        }
        if (selector is "r" or "c")
        {
            var x = get("x", 0); var y = get("y", 0);
            var width = get("w", int.MaxValue); var height = get("h", int.MaxValue);
            _images.RemoveAll(image => image.Protocol == "kitty" && Intersects(image, x, y, width, height, selector == "c", row, column));
            return;
        }
        var requestedId = get("i", 0);
        if (action == "D" || requestedId == 0)
            _images.RemoveAll(image => image.Protocol == "kitty");
        else
            _images.RemoveAll(image => image.Protocol == "kitty" && (image.Id == requestedId || image.Id == 0));
        if (selector == "i")
        {
            // Delete by id is a placement-only delete; image data remains reusable via a=p.
        }
    }

    private static bool Intersects(TerminalInlineImage image, int x, int y, int width, int height, bool columnOnly, int row, int column)
    {
        var imageColumns = Math.Max(1, image.CellsWide);
        var imageRows = Math.Max(1, image.CellsHigh);
        var imageX = image.Column;
        var imageY = image.Row;
        if (columnOnly)
            return imageColumns > 0 && image.Column >= x && image.Column < x + Math.Max(1, width);
        var xEnd = width == int.MaxValue ? int.MaxValue : x + Math.Max(0, width);
        var yEnd = height == int.MaxValue ? int.MaxValue : y + Math.Max(0, height);
        return imageX < xEnd && imageX + imageColumns > x && imageY < yEnd && imageY + imageRows > y;
    }

    public bool FeedOsc1337(string body, int row = 0, int column = 0)
    {
        if (!body.StartsWith("File=", StringComparison.Ordinal)) return false;
        var separator = body.IndexOf(':');
        if (separator < 0) return false;
        var args = body[5..separator].Split(';', StringSplitOptions.RemoveEmptyEntries);
        var inline = args.Any(arg => arg.Equals("inline=1", StringComparison.OrdinalIgnoreCase));
        if (!inline) return false;
        int widthCells = 0, heightCells = 0;
        foreach (var arg in args)
        {
            var eq = arg.IndexOf('=');
            if (eq <= 0) continue;
            var key = arg[..eq].Trim();
            var value = arg[(eq + 1)..].Trim();
            if (value.EndsWith("px", StringComparison.OrdinalIgnoreCase)) value = value[..^2];
            if (!int.TryParse(value, out var number) || number <= 0) continue;
            if (key.Equals("width", StringComparison.OrdinalIgnoreCase) && !arg.EndsWith("px", StringComparison.OrdinalIgnoreCase)) widthCells = Math.Min(number, MaxDimension);
            if (key.Equals("height", StringComparison.OrdinalIgnoreCase) && !arg.EndsWith("px", StringComparison.OrdinalIgnoreCase)) heightCells = Math.Min(number, MaxDimension);
        }
        var payload = body[(separator + 1)..];
        try
        {
            var bytes = Convert.FromBase64String(payload);
            if (bytes.Length > MaxImageBytes) { LastError = Localization.TCurrent("i18n.terminal_core.image.image_too_large"); return false; }
            var format = bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF ? "jpeg" : "png";
            Add(new TerminalInlineImage("iterm2", format, 0, 0, bytes, Row: row, Column: column,
                CellsWide: widthCells, CellsHigh: heightCells));
            return true;
        }
        catch (FormatException) { LastError = Localization.TCurrent("i18n.terminal_core.image.invalid_base64"); return false; }
    }

    public bool FeedSixel(string body, int row = 0, int column = 0)
    {
        var q = body.IndexOf('q');
        if (q < 0) return false;
        var decoded = TerminalSixelDecoder.Decode(body[(q + 1)..], out var error);
        if (decoded is null) { LastError = error; return false; }
        Add(new TerminalInlineImage("sixel", "rgba", decoded.Width, decoded.Height, [], decoded.Rgba, row, column));
        return true;
    }

    public void Clear()
    {
        _images.Clear();
        _pending.Clear();
        _stored.Clear();
    }

    /// <summary>Shifts image rows after scrollback lines are removed from the top and prunes off-screen images.</summary>
    public void ShiftRows(int removedLines)
    {
        if (removedLines <= 0 || _images.Count == 0) return;
        for (var i = 0; i < _images.Count; i++)
            _images[i] = _images[i] with { Row = _images[i].Row - removedLines };
        _images.RemoveAll(image => image.Row < -Math.Max(64, image.CellsHigh));
    }

    private void Add(TerminalInlineImage image)
    {
        _images.Add(image);
        while (_images.Count > MaxImages) _images.RemoveAt(0);
        LastError = string.Empty;
    }
}

public static class TerminalSixelDecoder
{
    public sealed record Result(int Width, int Height, byte[] Rgba);

    public static Result? Decode(string data, out string error)
    {
        error = string.Empty;
        var registers = new Dictionary<int, (byte R, byte G, byte B)>();
        var pixels = new Dictionary<(int X, int Y), (byte R, byte G, byte B)>();
        int x = 0, y = 0, maxX = 0, maxY = 0;
        var selected = 0;
        var i = 0;
        var repeat = 1;
        while (i < data.Length)
        {
            var ch = data[i++];
            if (ch == '\x1b' || ch == '\x07' || ch == '\n' || ch == '\r') continue;
            if (ch == '!')
            {
                var start = i;
                while (i < data.Length && char.IsDigit(data[i])) i++;
                if (!int.TryParse(data[start..i], out repeat) || repeat < 1) repeat = 1;
                repeat = Math.Min(repeat, 4096);
                continue;
            }
            if (ch == '#')
            {
                var start = i;
                while (i < data.Length && char.IsDigit(data[i])) i++;
                if (!int.TryParse(data[start..i], out selected)) selected = 0;
                if (i < data.Length && data[i] == ';')
                {
                    // Color register definition: #n;mode;r;g;b
                    var parts = new List<int> { selected };
                    while (i < data.Length && data[i] == ';')
                    {
                        i++;
                        var numberStart = i;
                        while (i < data.Length && char.IsDigit(data[i])) i++;
                        parts.Add(int.TryParse(data[numberStart..i], out var n) ? n : 0);
                    }
                    if (parts.Count >= 5)
                        registers[selected] = ((byte)Math.Clamp(parts[2] * 255 / 100, 0, 255),
                            (byte)Math.Clamp(parts[3] * 255 / 100, 0, 255), (byte)Math.Clamp(parts[4] * 255 / 100, 0, 255));
                }
                continue;
            }
            if (ch == '"')
            {
                while (i < data.Length && data[i] is >= '0' and <= '9' or ';') i++;
                continue;
            }
            if (ch == '$') { x = 0; continue; }
            if (ch == '-') { x = 0; y += 6; continue; }
            if (ch is >= '?' and <= '~')
            {
                var bits = ch - '?';
                if (!registers.TryGetValue(selected, out var color))
                    color = ((byte)((selected * 53) % 256), (byte)((selected * 97) % 256), (byte)((selected * 131) % 256));
                for (var r = 0; r < 6; r++)
                {
                    if ((bits & (1 << r)) == 0) continue;
                    for (var k = 0; k < repeat; k++)
                    {
                        var px = x + k;
                        var py = y + r;
                        if (px >= TerminalImageState.MaxDimension || py >= TerminalImageState.MaxDimension)
                        {
                            error = Localization.TCurrent("i18n.terminal_core.image.sixel_dimension_limit_exceeded");
                            return null;
                        }
                        pixels[(px, py)] = color;
                        maxX = Math.Max(maxX, px + 1);
                        maxY = Math.Max(maxY, py + 1);
                    }
                }
                x += repeat;
                repeat = 1;
            }
        }
        if (maxX <= 0 || maxY <= 0) { error = Localization.TCurrent("i18n.terminal_core.image.sixel_no_pixel_data"); return null; }
        if ((long)maxX * maxY > TerminalImageState.MaxPixels) { error = Localization.TCurrent("i18n.terminal_core.image.sixel_pixel_limit_exceeded"); return null; }
        var rgba = new byte[maxX * maxY * 4];
        foreach (var ((px, py), color) in pixels)
        {
            var offset = (py * maxX + px) * 4;
            rgba[offset] = color.R; rgba[offset + 1] = color.G; rgba[offset + 2] = color.B; rgba[offset + 3] = 255;
        }
        return new Result(maxX, maxY, rgba);
    }
}
