using System.Text;

namespace Attoy.Terminal;

public sealed record TerminalInlineImage(
    string Protocol, string Format, int Width, int Height, byte[] Data,
    byte[]? Rgba = null, int Row = 0, int Column = 0, int CellsWide = 0, int CellsHigh = 0, int Id = 0);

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
        public int Width;
        public int Height;
        public string Format = "png";
        public int Columns;
        public int Rows;
    }

    private readonly List<TerminalInlineImage> _images = [];
    private readonly Dictionary<int, PendingKitty> _pending = [];
    public IReadOnlyList<TerminalInlineImage> Images => _images;
    public string LastError { get; private set; } = string.Empty;

    public bool FeedApc(string body, int row = 0, int column = 0)
    {
        if (string.IsNullOrEmpty(body) || body[0] != 'G') return false;
        var payloadStart = body.IndexOf(';');
        var control = payloadStart >= 0 ? body[1..payloadStart] : body[1..];
        var payload = payloadStart >= 0 ? body[(payloadStart + 1)..] : string.Empty;
        var fields = control.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(part => part.Split('=', 2))
            .Where(pair => pair.Length == 2)
            .ToDictionary(pair => pair[0], pair => pair[1], StringComparer.Ordinal);
        int Get(string key, int fallback = 0) => fields.TryGetValue(key, out var value) && int.TryParse(value, out var parsed) ? parsed : fallback;
        var id = Get("i", 1);
        var more = Get("m", 0) == 1;
        var hasFormat = fields.TryGetValue("f", out var formatValue);
        var format = !hasFormat ? "png" : Get("f", 100) switch { 100 => "png", 24 => "rgb", 32 => "rgba", _ => "unknown" };
        if (hasFormat && format == "unknown") { LastError = "不支持的 Kitty 图片格式"; return false; }
        var action = fields.GetValueOrDefault("a", "T");
        if (action is "d" or "D")
        {
            var requestedId = Get("i", 0);
            _images.RemoveAll(image => image.Protocol == "kitty" &&
                (action == "D" || requestedId == 0 || image.Id == requestedId || image.Id == 0));
            return true;
        }
        if (!_pending.TryGetValue(id, out var pending))
            _pending[id] = pending = new PendingKitty();
        if (hasFormat) pending.Format = format;
        if (fields.ContainsKey("s")) pending.Width = Get("s", pending.Width);
        if (fields.ContainsKey("v")) pending.Height = Get("v", pending.Height);
        if (fields.ContainsKey("c")) pending.Columns = Get("c", pending.Columns);
        if (fields.ContainsKey("r")) pending.Rows = Get("r", pending.Rows);
        if (pending.Base64.Length + payload.Length > MaxImageBytes * 2)
        {
            LastError = "Kitty 图片超过大小上限";
            _pending.Remove(id);
            return false;
        }
        pending.Base64.Append(payload);
        if (more) return true;
        _pending.Remove(id);
        try
        {
            var bytes = Convert.FromBase64String(pending.Base64.ToString());
            if (bytes.Length > MaxImageBytes) { LastError = "图片超过 4 MiB 上限"; return false; }
            var width = pending.Width;
            var height = pending.Height;
            byte[]? rgba = null;
            if (pending.Format is "rgb" or "rgba")
            {
                var channels = pending.Format == "rgba" ? 4 : 3;
                if (width <= 0 || height <= 0 || (long)width * height * channels != bytes.Length) { LastError = "RGB 像素尺寸不匹配"; return false; }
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
            {
                LastError = "图片像素超过上限";
                return false;
            }
            Add(new TerminalInlineImage("kitty", pending.Format, width, height, bytes, Rgba: rgba, Row: row, Column: column,
                CellsWide: pending.Columns, CellsHigh: pending.Rows, Id: id));
            return true;
        }
        catch (FormatException) { LastError = "图片 base64 无效"; return false; }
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
            if (bytes.Length > MaxImageBytes) { LastError = "图片超过 4 MiB 上限"; return false; }
            var format = bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF ? "jpeg" : "png";
            Add(new TerminalInlineImage("iterm2", format, 0, 0, bytes, Row: row, Column: column,
                CellsWide: widthCells, CellsHigh: heightCells));
            return true;
        }
        catch (FormatException) { LastError = "图片 base64 无效"; return false; }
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
                            error = "Sixel 尺寸超过上限";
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
        if (maxX <= 0 || maxY <= 0) { error = "Sixel 无像素数据"; return null; }
        if ((long)maxX * maxY > TerminalImageState.MaxPixels) { error = "Sixel 像素超过上限"; return null; }
        var rgba = new byte[maxX * maxY * 4];
        foreach (var ((px, py), color) in pixels)
        {
            var offset = (py * maxX + px) * 4;
            rgba[offset] = color.R; rgba[offset + 1] = color.G; rgba[offset + 2] = color.B; rgba[offset + 3] = 255;
        }
        return new Result(maxX, maxY, rgba);
    }
}
