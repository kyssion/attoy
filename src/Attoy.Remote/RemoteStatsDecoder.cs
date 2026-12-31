using System.Globalization;
using Attoy.Core.I18n;

namespace Attoy.Remote;

/// <summary>
/// Stateful decoder for the bounded monitor line protocol. It validates every numeric
/// field, bounds collection sizes and computes interval samples from consecutive readings.
/// </summary>
public sealed class RemoteStatsDecoder
{
    private const int MaxCores = 256;
    private const int MaxDisks = 128;
    private const int MaxGpus = 16;
    private const int MaxLineChars = 16384;

    private sealed record CoreCounters(string Id, ulong Busy, ulong Total);

    private RemoteStatsCounters? _previous;
    private IReadOnlyList<CoreCounters> _previousCores = [];
    private string _previousPrimary = string.Empty;
    private readonly List<CoreCounters> _cores = [];
    private readonly List<RemoteDiskUsage> _disks = [];
    private readonly List<RemoteGpuStats> _gpus = [];
    private string _primary = string.Empty;
    private ulong? _swapTotalKiB;
    private ulong? _swapFreeKiB;
    private RemoteLoadAverage? _load;

    /// <summary>
    /// Accepts one output line. Returns false with <paramref name="error"/> set for unsupported
    /// platforms or malformed output; otherwise true, with <paramref name="sample"/> set once a
    /// complete interval reading is available.
    /// </summary>
    public bool TryAccept(string line, out RemoteStatsSample? sample, out string? error)
    {
        sample = null;
        error = null;
        if (line.Length > MaxLineChars)
        {
            error = Localization.TCurrent("i18n.remote.stats_line_too_long");
            return false;
        }
        var text = line.Trim();
        if (text.Length == 0) return true;

        if (text.StartsWith("gop-stats-unsupported", StringComparison.Ordinal))
        {
            var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var platform = parts.Length == 2 ? parts[1] : "unknown";
            error = Localization.FormatCurrent("i18n.remote.stats_unsupported_platform", platform);
            return false;
        }
        if (text.StartsWith("gop-stats-v2", StringComparison.Ordinal))
        {
            if (!TryParseStats(text, out var current, out error)) return false;
            return AcceptCounters(current, out sample, out error);
        }
        if (text.StartsWith("gop-core ", StringComparison.Ordinal))
        {
            if (!TryParseCore(text, out var core, out error)) return false;
            if (_cores.Count >= MaxCores) { error = Localization.TCurrent("i18n.remote.stats_too_many_cores"); return false; }
            _cores.Add(core);
            return true;
        }
        if (text.StartsWith("gop-net-primary ", StringComparison.Ordinal))
        {
            var name = text["gop-net-primary ".Length..].Trim();
            if (name == "-") name = string.Empty;
            if (name.Length > 64 || name.Any(char.IsControl) || name.Any(char.IsWhiteSpace))
            {
                error = Localization.TCurrent("i18n.remote.stats_invalid_network_interface");
                return false;
            }
            _primary = name;
            return true;
        }
        if (text.StartsWith("attoy-swap ", StringComparison.Ordinal))
        {
            var parts = text["attoy-swap ".Length..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2 ||
                !ulong.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var total) ||
                !ulong.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var free) ||
                free > total || total > ulong.MaxValue >> 10)
            {
                error = Localization.TCurrent("i18n.remote.stats_invalid_swap");
                return false;
            }
            _swapTotalKiB = total;
            _swapFreeKiB = free;
            return true;
        }
        if (text.StartsWith("attoy-load ", StringComparison.Ordinal))
        {
            var parts = text["attoy-load ".Length..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 3 ||
                !TryParseFinite(parts[0], out var one) ||
                !TryParseFinite(parts[1], out var five) ||
                !TryParseFinite(parts[2], out var fifteen) ||
                one < 0 || five < 0 || fifteen < 0)
            {
                error = Localization.TCurrent("i18n.remote.stats_invalid_load");
                return false;
            }
            _load = new RemoteLoadAverage(one, five, fifteen);
            return true;
        }
        if (text.StartsWith("attoy-disk ", StringComparison.Ordinal))
        {
            if (!TryParseDisk(text["attoy-disk ".Length..], out var disk))
            {
                error = Localization.TCurrent("i18n.remote.stats_invalid_disk");
                return false;
            }
            if (_disks.Count >= MaxDisks) { error = Localization.TCurrent("i18n.remote.stats_too_many_disks"); return false; }
            _disks.Add(disk);
            return true;
        }
        if (text.StartsWith("gop-gpu-nvidia ", StringComparison.Ordinal))
        {
            if (_gpus.Count >= MaxGpus) { error = Localization.TCurrent("i18n.remote.stats_too_many_gpus"); return false; }
            var gpu = ParseNvidiaGpu(text["gop-gpu-nvidia ".Length..]);
            if (gpu is not null) _gpus.Add(gpu);
            return true;
        }
        if (text.StartsWith("gop-gpu-", StringComparison.Ordinal) || text.StartsWith("attoy-gpu ", StringComparison.Ordinal))
        {
            // GPU probes are optional and vendor output is allowed to be partial; ignore unknown formats.
            return true;
        }
        if (text.StartsWith("attoy-", StringComparison.Ordinal))
        {
            // Forward-compatible optional fields from newer samplers.
            return true;
        }
        error = Localization.TCurrent("i18n.remote.stats_unrecognized_line");
        return false;
    }

    private bool AcceptCounters(RemoteStatsCounters current, out RemoteStatsSample? sample, out string? error)
    {
        sample = null;
        error = null;
        var coresSnapshot = _cores.ToList();
        if (_previous is null)
        {
            _previous = current;
            _previousCores = coresSnapshot;
            _previousPrimary = _primary;
            ResetPending();
            return true;
        }

        var before = _previous;
        var previousCores = _previousCores;
        var previousPrimary = _previousPrimary;
        var cpuDelta = current.CpuTotal >= before.CpuTotal ? current.CpuTotal - before.CpuTotal : 0;
        var seconds = current.UptimeSeconds - before.UptimeSeconds;
        var validDelta = cpuDelta > 0 && seconds > 0;
        _previous = current;
        _previousCores = coresSnapshot;
        _previousPrimary = _primary;
        if (!validDelta)
        {
            ResetPending();
            return true;
        }

        var cpu = Math.Clamp(
            (double)(current.CpuBusy >= before.CpuBusy ? current.CpuBusy - before.CpuBusy : 0) * 100 / cpuDelta,
            0, 100);
        var cores = new List<RemoteCpuCore>();
        foreach (var core in coresSnapshot)
        {
            var prev = previousCores.FirstOrDefault(c => c.Id == core.Id);
            if (prev is null || core.Total <= prev.Total || core.Busy < prev.Busy) continue;
            var pct = Math.Clamp((double)(core.Busy - prev.Busy) * 100 / (core.Total - prev.Total), 0, 100);
            cores.Add(new RemoteCpuCore(core.Id, pct));
        }

        ulong? swapUsed = null, swapTotal = null;
        if (_swapTotalKiB is { } totalK && _swapFreeKiB is { } freeK && totalK >= freeK)
        {
            swapTotal = totalK << 10;
            swapUsed = (totalK - freeK) << 10;
        }
        var interfaceChanged = !string.Equals(previousPrimary, _primary, StringComparison.Ordinal);
        sample = new RemoteStatsSample
        {
            CpuPercent = cpu,
            Cores = cores,
            MemoryUsedBytes = (current.MemoryTotalKiB - current.MemoryAvailableKiB) << 10,
            MemoryTotalBytes = current.MemoryTotalKiB << 10,
            SwapUsedBytes = swapUsed,
            SwapTotalBytes = swapTotal,
            ReceiveBytesPerSecond = interfaceChanged ? 0 : Rate(before.ReceiveBytes, current.ReceiveBytes, seconds),
            SendBytesPerSecond = interfaceChanged ? 0 : Rate(before.SendBytes, current.SendBytes, seconds),
            UptimeSeconds = current.UptimeSeconds,
            NetworkInterface = _primary,
            LoadAverage = _load,
            Disks = _disks.ToList(),
            Gpus = _gpus.ToList(),
        };
        ResetPending();
        return true;
    }

    private void ResetPending()
    {
        _cores.Clear();
        _disks.Clear();
        _gpus.Clear();
        _primary = string.Empty;
        _swapTotalKiB = null;
        _swapFreeKiB = null;
        _load = null;
    }

    private static double Rate(ulong before, ulong after, double seconds)
    {
        if (after < before || seconds <= 0) return 0;
        return (after - before) / seconds;
    }

    private static bool TryParseStats(string text, out RemoteStatsCounters counters, out string? error)
    {
        counters = null!;
        error = null;
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 8 || parts[0] != "gop-stats-v2")
        {
            error = Localization.TCurrent("i18n.remote.stats_invalid_reading");
            return false;
        }
        var values = new ulong[6];
        for (var i = 0; i < values.Length; i++)
        {
            if (!ulong.TryParse(parts[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out values[i]))
            {
                error = Localization.TCurrent("i18n.remote.stats_invalid_number");
                return false;
            }
        }
        if (!TryParseFinite(parts[7], out var uptime) || uptime < 0)
        {
            error = Localization.TCurrent("i18n.remote.stats_invalid_uptime");
            return false;
        }
        if (values[4] == 0 || values[5] > values[4] || values[4] > ulong.MaxValue >> 10)
        {
            error = Localization.TCurrent("i18n.remote.stats_invalid_memory");
            return false;
        }
        counters = new RemoteStatsCounters(values[0], values[1], values[2], values[3], values[4], values[5], uptime);
        return true;
    }

    private static bool TryParseCore(string text, out CoreCounters core, out string? error)
    {
        core = null!;
        error = null;
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 4 || parts[0] != "gop-core")
        {
            error = Localization.TCurrent("i18n.remote.stats_invalid_core_reading");
            return false;
        }
        var id = parts[1];
        if (id.Length is 0 or > 8 || id.Any(c => !char.IsAsciiLetterOrDigit(c)))
        {
            error = Localization.TCurrent("i18n.remote.stats_invalid_core_id");
            return false;
        }
        if (!ulong.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var busy) ||
            !ulong.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out var total) ||
            busy > total)
        {
            error = Localization.TCurrent("i18n.remote.stats_invalid_core_counters");
            return false;
        }
        core = new CoreCounters(id, busy, total);
        return true;
    }

    private static bool TryParseDisk(string payload, out RemoteDiskUsage disk)
    {
        disk = null!;
        var trimmed = payload.Trim();
        var lastSpace = trimmed.LastIndexOf(' ');
        if (lastSpace <= 0) return false;
        var availText = trimmed[(lastSpace + 1)..];
        var remainder = trimmed[..lastSpace].TrimEnd();
        var secondSpace = remainder.LastIndexOf(' ');
        if (secondSpace <= 0) return false;
        var totalText = remainder[(secondSpace + 1)..];
        var mount = remainder[..secondSpace].Trim();
        if (mount.Length is 0 or > 512 || mount.Any(char.IsControl)) return false;
        if (!ulong.TryParse(totalText, NumberStyles.None, CultureInfo.InvariantCulture, out var totalK) ||
            !ulong.TryParse(availText, NumberStyles.None, CultureInfo.InvariantCulture, out var availK) ||
            availK > totalK || totalK > ulong.MaxValue >> 10)
            return false;
        disk = new RemoteDiskUsage(mount, totalK << 10, availK << 10);
        return true;
    }

    private static RemoteGpuStats? ParseNvidiaGpu(string payload)
    {
        var parts = payload.Split(',').Select(p => p.Trim()).ToArray();
        if (parts.Length < 2) return null;
        var name = parts[1];
        if (name.Length == 0) name = "NVIDIA GPU";
        if (name.Length > 120) name = name[..120];
        double? util = ParseOptionalNumber(parts.Length > 2 ? parts[2] : null);
        double? memUsedMiB = ParseOptionalNumber(parts.Length > 3 ? parts[3] : null);
        double? memTotalMiB = ParseOptionalNumber(parts.Length > 4 ? parts[4] : null);
        double? temp = ParseOptionalNumber(parts.Length > 5 ? parts[5] : null);
        double? power = ParseOptionalNumber(parts.Length > 6 ? parts[6] : null);
        return new RemoteGpuStats(
            "nvidia",
            name,
            util,
            memUsedMiB is { } used ? (ulong)Math.Max(0, used) * 1024UL * 1024UL : null,
            memTotalMiB is { } total ? (ulong)Math.Max(0, total) * 1024UL * 1024UL : null,
            temp,
            power);
    }

    private static double? ParseOptionalNumber(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var normalized = text.Trim();
        if (normalized.StartsWith('[') || normalized.Equals("N/A", StringComparison.OrdinalIgnoreCase)) return null;
        return double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) &&
               double.IsFinite(value) ? value : null;
    }

    private static bool TryParseFinite(string text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
}
