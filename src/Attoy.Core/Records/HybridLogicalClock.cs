using System.Globalization;

namespace Attoy.Core.Records;

/// <summary>
/// Issues stamps that never go backwards, even when the system clock does or
/// records from a device whose clock is ahead have been observed.
/// </summary>
public sealed class HybridLogicalClock
{
    private long _wall;
    private uint _counter;

    public HybridLogicalClock(string device)
    {
        if (device is null || device.Length != Stamp.DeviceDigits || !IsLowerHex(device))
            throw new ArgumentException($"device must be {Stamp.DeviceDigits} lowercase hex characters", nameof(device));
        Device = device;
    }

    public string Device { get; }

    /// <summary>Issues a stamp later than every one issued or observed before.</summary>
    public Stamp Next(DateTimeOffset now)
    {
        var wall = now.ToUnixTimeMilliseconds();
        if (wall > _wall)
        {
            _wall = wall;
            _counter = 0;
        }
        else if (_counter < Stamp.MaxCounter)
        {
            _counter++;
        }
        else
        {
            _wall++;
            _counter = 0;
        }
        return Stamp.Make(_wall, _counter, Device);
    }

    /// <summary>Moves the clock past a stamp that came from elsewhere.</summary>
    public void Observe(Stamp stamp)
    {
        if (!stamp.IsValid) return;
        var wall = stamp.WallMilliseconds;
        var counter = stamp.Counter;
        if (wall > _wall || (wall == _wall && counter > _counter))
        {
            _wall = wall;
            _counter = counter;
        }
    }

    /// <summary>Text stored in meta("clock"): wall and counter without the device suffix.</summary>
    public string SaveText =>
        string.Create(CultureInfo.InvariantCulture, $"{_wall:x12}.{_counter:x4}");

    public void Load(string? text)
    {
        if (string.IsNullOrEmpty(text) || text.Length != Stamp.WallDigits + 1 + Stamp.CounterDigits)
            return;
        var stampText = text + "." + Device;
        if (!Stamp.TryParse(stampText, out var stamp)) return;
        _wall = stamp.WallMilliseconds;
        _counter = stamp.Counter;
    }

    private static bool IsLowerHex(string text)
    {
        foreach (var c in text)
            if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
                return false;
        return true;
    }
}
