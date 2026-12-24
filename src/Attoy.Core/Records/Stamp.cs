using System.Globalization;

namespace Attoy.Core.Records;

/// <summary>
/// Orders the versions of one record across devices.
/// Format: "&lt;wall ms:12 hex&gt;.&lt;counter:4 hex&gt;.&lt;device:8 hex&gt;".
/// Because every field is fixed-width lowercase hex, ordinal string comparison
/// compares stamps as clocks. The format matches Motty's configstore stamp so
/// records can be compared and imported without conversion.
/// </summary>
public readonly record struct Stamp(string Value) : IComparable<Stamp>, IEquatable<Stamp>
{
    public const int WallDigits = 12;
    public const int CounterDigits = 4;
    public const int DeviceDigits = 8;
    public const int Length = WallDigits + 1 + CounterDigits + 1 + DeviceDigits;
    public const uint MaxCounter = (1u << (4 * CounterDigits)) - 1;

    /// <summary>How far ahead of the local clock a received stamp may be.</summary>
    public static readonly TimeSpan MaxFuture = TimeSpan.FromDays(7);

    public bool IsValid
    {
        get
        {
            var text = Value;
            if (text is null || text.Length != Length) return false;
            if (text[WallDigits] != '.' || text[WallDigits + 1 + CounterDigits] != '.') return false;
            for (var i = 0; i < Length; i++)
            {
                if (i == WallDigits || i == WallDigits + 1 + CounterDigits) continue;
                var c = text[i];
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))) return false;
            }
            return true;
        }
    }

    public DateTimeOffset Time
    {
        get
        {
            if (!IsValid || !TryParseParts(Value, out var wall, out _)) return default;
            return DateTimeOffset.FromUnixTimeMilliseconds(wall);
        }
    }

    public long WallMilliseconds =>
        IsValid && TryParseParts(Value, out var wall, out _) ? wall : 0;

    public uint Counter =>
        IsValid && TryParseParts(Value, out _, out var counter) ? counter : 0;

    public static Stamp Make(long wallMs, uint counter, string device) =>
        new(string.Create(CultureInfo.InvariantCulture,
            $"{wallMs:x12}.{counter:x4}.{device}"));

    /// <summary>A stamp sorting before every stamp issued at or after <paramref name="time"/>.</summary>
    public static Stamp Cutoff(DateTimeOffset time) =>
        new(string.Create(CultureInfo.InvariantCulture, $"{time.ToUnixTimeMilliseconds():x12}"));

    public static bool TryParse(string? text, out Stamp stamp)
    {
        var candidate = new Stamp(text ?? string.Empty);
        if (!candidate.IsValid)
        {
            stamp = default;
            return false;
        }
        stamp = candidate;
        return true;
    }

    internal static bool TryParseParts(string stamp, out long wall, out uint counter)
    {
        wall = 0;
        counter = 0;
        if (stamp.Length < WallDigits + 1 + CounterDigits) return false;
        if (!long.TryParse(stamp.AsSpan(0, WallDigits), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out wall)) return false;
        if (!uint.TryParse(stamp.AsSpan(WallDigits + 1, CounterDigits), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out counter)) return false;
        return true;
    }

    public int CompareTo(Stamp other) => string.CompareOrdinal(Value ?? string.Empty, other.Value ?? string.Empty);

    public static bool operator <(Stamp left, Stamp right) => left.CompareTo(right) < 0;
    public static bool operator >(Stamp left, Stamp right) => left.CompareTo(right) > 0;
    public static bool operator <=(Stamp left, Stamp right) => left.CompareTo(right) <= 0;
    public static bool operator >=(Stamp left, Stamp right) => left.CompareTo(right) >= 0;

    public override string ToString() => Value ?? string.Empty;
}
