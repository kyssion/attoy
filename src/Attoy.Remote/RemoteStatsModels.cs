using System.Globalization;

namespace Attoy.Remote;

/// <summary>One line-accumulated counter reading from the remote monitor command.</summary>
public sealed record RemoteStatsCounters(
    ulong CpuBusy,
    ulong CpuTotal,
    ulong ReceiveBytes,
    ulong SendBytes,
    ulong MemoryTotalKiB,
    ulong MemoryAvailableKiB,
    double UptimeSeconds);

public sealed record RemoteCpuCore(string Id, double Percent);

/// <summary>One accelerator reported by the optional GPU probe.</summary>
public sealed record RemoteGpuStats(
    string Source,
    string Name,
    double? UtilizationPercent,
    ulong? MemoryUsedBytes,
    ulong? MemoryTotalBytes,
    double? TemperatureCelsius,
    double? PowerWatts);

public sealed record RemoteDiskUsage(string MountPoint, ulong TotalBytes, ulong AvailableBytes)
{
    public ulong UsedBytes => TotalBytes > AvailableBytes ? TotalBytes - AvailableBytes : 0;
    public double UsedPercent => TotalBytes == 0 ? 0 : (double)UsedBytes * 100 / TotalBytes;
}

public sealed record RemoteLoadAverage(double OneMinute, double FiveMinutes, double FifteenMinutes);

/// <summary>A computed interval sample. Rates and percentages are derived client-side from two readings.</summary>
public sealed record RemoteStatsSample
{
    public double CpuPercent { get; init; }
    public IReadOnlyList<RemoteCpuCore> Cores { get; init; } = [];
    public ulong MemoryUsedBytes { get; init; }
    public ulong MemoryTotalBytes { get; init; }
    public ulong? SwapUsedBytes { get; init; }
    public ulong? SwapTotalBytes { get; init; }
    public double ReceiveBytesPerSecond { get; init; }
    public double SendBytesPerSecond { get; init; }
    public double UptimeSeconds { get; init; }
    public string NetworkInterface { get; init; } = string.Empty;
    public RemoteLoadAverage? LoadAverage { get; init; }
    public IReadOnlyList<RemoteDiskUsage> Disks { get; init; } = [];
    public IReadOnlyList<RemoteGpuStats> Gpus { get; init; } = [];
    public double MemoryPercent => MemoryTotalBytes == 0 ? 0 : (double)MemoryUsedBytes * 100 / MemoryTotalBytes;
}

public static class RemoteStatsFormat
{
    private static readonly string[] Units = ["B", "KiB", "MiB", "GiB", "TiB", "PiB"];

    public static string Bytes(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value) || value <= 0) return "0 B";
        var unit = 0;
        while (value >= 1024 && unit < Units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return value.ToString(unit == 0 ? "0" : "0.##", CultureInfo.InvariantCulture) + " " + Units[unit];
    }

    public static string Bytes(ulong value) => Bytes((double)value);

    public static string Rate(double bytesPerSecond) => Bytes(bytesPerSecond) + "/s";

    public static string Uptime(double seconds)
    {
        if (double.IsNaN(seconds) || seconds < 0) return "—";
        var span = TimeSpan.FromSeconds(seconds);
        if (span.TotalDays >= 1) return $"{(int)span.TotalDays}天 {span.Hours}小时 {span.Minutes}分";
        if (span.TotalHours >= 1) return $"{(int)span.TotalHours}小时 {span.Minutes}分";
        if (span.TotalMinutes >= 1) return $"{(int)span.TotalMinutes}分 {span.Seconds}秒";
        return $"{span.Seconds}秒";
    }
}
