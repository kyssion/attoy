using Attoy.Core.Records;

namespace Attoy.Tests.Records;

[TestClass]
public sealed class StampAndClockTests
{
    private static readonly DateTimeOffset Epoch = DateTimeOffset.FromUnixTimeMilliseconds(0x1234567890);

    [TestMethod]
    public void Stamp_format_is_fixed_width_lower_hex_and_parses()
    {
        var stamp = Stamp.Make(0x1234567890, 0x000a, "deadbeef");
        Assert.AreEqual("001234567890.000a.deadbeef", stamp.Value);
        Assert.AreEqual(Stamp.Length, stamp.Value.Length);
        Assert.IsTrue(stamp.IsValid);
        Assert.AreEqual(Epoch, stamp.Time);
        Assert.AreEqual(0x1234567890L, stamp.WallMilliseconds);
        Assert.AreEqual(10u, stamp.Counter);
        Assert.IsTrue(Stamp.TryParse(stamp.Value, out var parsed));
        Assert.AreEqual(stamp, parsed);
    }

    [TestMethod]
    public void Stamp_ordering_is_clock_order()
    {
        var early = Stamp.Make(1000, 0, "aaaaaaaa");
        var sameMs = Stamp.Make(1000, 1, "00000000");
        var nextMs = Stamp.Make(1001, 0, "00000000");
        var deviceTie = Stamp.Make(1000, 0, "bbbbbbbb");
        Assert.IsTrue(early < sameMs);
        Assert.IsTrue(sameMs < nextMs);
        Assert.IsTrue(early < deviceTie);
        Assert.IsTrue(deviceTie < sameMs);
    }

    [TestMethod]
    public void Invalid_stamps_are_rejected()
    {
        foreach (var text in new[] { "", "abc", "001234567890.000a.deadbee", "001234567890.000a.DEADBEEF", "00123456789g.000a.deadbeef", "001234567890-000a-deadbeef" })
        {
            Assert.IsFalse(new Stamp(text).IsValid, $"expected invalid: {text}");
            Assert.IsFalse(Stamp.TryParse(text, out _));
        }
    }

    [TestMethod]
    public void Clock_never_goes_backwards_and_observes_remote_stamps()
    {
        var clock = new HybridLogicalClock("deadbeef");
        var first = clock.Next(Epoch);
        Assert.AreEqual("000000000001.0000.deadbeef", new HybridLogicalClock("deadbeef").Next(DateTimeOffset.FromUnixTimeMilliseconds(1)).Value);
        var offline = new HybridLogicalClock("deadbeef");
        var a = offline.Next(Epoch);
        var b = offline.Next(Epoch.AddMilliseconds(-5000)); // clock moved backwards: stamp must still advance
        Assert.IsTrue(b > a);
        Assert.AreEqual(a.WallMilliseconds, b.WallMilliseconds);
        Assert.AreEqual(a.Counter + 1, b.Counter);

        var remote = Stamp.Make(Epoch.ToUnixTimeMilliseconds() + 60_000, 4, "00000001");
        clock.Observe(remote);
        var after = clock.Next(Epoch);
        Assert.IsTrue(after > remote);
        Assert.AreEqual(remote.WallMilliseconds, after.WallMilliseconds);
        Assert.AreEqual(5u, after.Counter);
    }

    [TestMethod]
    public void Clock_counter_rolls_into_next_millisecond()
    {
        var clock = new HybridLogicalClock("0000000a");
        clock.Load($"{Epoch.ToUnixTimeMilliseconds():x12}.{Stamp.MaxCounter:x4}");
        var next = clock.Next(Epoch);
        Assert.AreEqual(Epoch.ToUnixTimeMilliseconds() + 1, next.WallMilliseconds);
        Assert.AreEqual(0u, next.Counter);
    }

    [TestMethod]
    public void Clock_saves_without_device_and_loads_back()
    {
        var clock = new HybridLogicalClock("01020304");
        var now = Epoch.AddSeconds(5);
        clock.Next(now);
        var saved = clock.SaveText;
        Assert.HasCount(17, saved);

        var restored = new HybridLogicalClock("01020304");
        restored.Load(saved);
        var next = restored.Next(now);
        Assert.AreEqual(now.ToUnixTimeMilliseconds(), next.WallMilliseconds);
        Assert.AreEqual(1u, next.Counter);
    }

    [TestMethod]
    public void Cutoff_stamp_sorts_before_same_time_stamps()
    {
        var cutoff = Stamp.Cutoff(Epoch);
        var issued = Stamp.Make(Epoch.ToUnixTimeMilliseconds(), 0, "00000000");
        Assert.IsTrue(cutoff < issued);
        Assert.AreEqual(Stamp.WallDigits, cutoff.Value.Length);
    }
}
