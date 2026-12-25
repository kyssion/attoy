namespace Attoy.Remote;

/// <summary>
/// Fixed, non-interpolated remote monitor script. The command is generated only from a
/// validated interval, so no user text reaches the remote shell.
/// </summary>
public static class RemoteStatsCommand
{
    public const string Marker = "# motty-stats-v2";
    public const int DefaultMaxLineBytes = 16384;
    public static readonly IReadOnlyList<int> AllowedIntervals = [1, 2, 5, 10, 30, 60];

    private const string ScriptTemplate = """
# motty-stats-v2
LC_ALL=C
export LC_ALL
if [ ! -r /proc/stat ] || [ ! -r /proc/meminfo ] || [ ! -r /proc/net/dev ] || [ ! -r /proc/uptime ]; then
	printf 'gop-stats-unsupported %s\n' "$(uname -s 2>/dev/null || printf unknown)"
	exit 0
fi
gpu_timeout=
if command -v timeout >/dev/null 2>&1; then
	gpu_timeout='timeout 3'
fi
gpu_probe() {
	if command -v nvidia-smi >/dev/null 2>&1; then
		$gpu_timeout nvidia-smi --query-gpu=index,name,utilization.gpu,memory.used,memory.total,temperature.gpu,power.draw --format=csv,noheader,nounits 2>/dev/null | head -n 8 | while IFS= read -r row; do
			printf 'gop-gpu-nvidia %s\n' "$row"
		done
	fi
}
sample() {
	core_count=0
	while read -r name cu cn cs ci cw cq csq cst _; do
		case $name in cpu[0-9]*)
			cb=$((cu + cn + cs + ${cq:-0} + ${csq:-0} + ${cst:-0}))
			ct=$((cb + ci + ${cw:-0}))
			printf 'gop-core %s %s %s\n' "${name#cpu}" "$cb" "$ct"
			core_count=$((core_count + 1))
			[ "$core_count" -ge 256 ] && break
			;;
		esac
	done </proc/stat
	read -r _ u n s i w q sq st _ </proc/stat
	busy=$((u + n + s + ${q:-0} + ${sq:-0} + ${st:-0}))
	total=$((busy + i + ${w:-0}))
	rx=0
	tx=0
	primary=
	if [ -r /proc/net/route ]; then
		while read -r device destination _; do
			if [ "$destination" = 00000000 ]; then primary=$device; break; fi
		done </proc/net/route
	fi
	while IFS=': ' read -r name r _ _ _ _ _ _ _ t _; do
		case $name in lo | '') continue ;; esac
		case $r in '' | *[!0-9]*) continue ;; esac
		case ${t:-0} in *[!0-9]*) continue ;; esac
		if [ -n "$primary" ] && [ "$name" != "$primary" ]; then continue; fi
		rx=$((rx + r))
		tx=$((tx + ${t:-0}))
	done </proc/net/dev
	mt=; ma=; mf=0; mb=0; mc=0; mr=0; ms=0; st=0; sf=0
	while read -r key value _; do
		case $key in
			MemTotal:) mt=$value ;;
			MemAvailable:) ma=$value ;;
			MemFree:) mf=$value ;;
			Buffers:) mb=$value ;;
			Cached:) mc=$value ;;
			SReclaimable:) mr=$value ;;
			Shmem:) ms=$value ;;
			SwapTotal:) st=$value ;;
			SwapFree:) sf=$value ;;
		esac
	done </proc/meminfo
	if [ -z "$ma" ] && [ -n "$mt" ]; then
		ma=$((mf + mb + mc + mr - ms))
		[ "$ma" -lt 0 ] && ma=0
		[ "$ma" -gt "$mt" ] && ma=$mt
	fi
	case $mt in '' | *[!0-9]*) return 1 ;; esac
	case $ma in '' | *[!0-9]*) return 1 ;; esac
	read -r up _ </proc/uptime
	case $up in '' | *[!0-9.]*) return 1 ;; esac
	printf 'gop-net-primary %s\n' "${primary:--}"
	printf 'attoy-swap %s %s\n' "${st:-0}" "${sf:-0}"
	if [ -r /proc/loadavg ]; then
		read -r l1 l5 l15 _ </proc/loadavg
		printf 'attoy-load %s %s %s\n' "$l1" "$l5" "$l15"
	fi
	if command -v df >/dev/null 2>&1; then
		df -Pk -x tmpfs -x devtmpfs -x proc -x sysfs -x cgroup -x cgroup2 -x devpts -x mqueue -x securityfs -x debugfs -x tracefs -x pstore -x hugetlbfs -x configfs -x fusectl -x bpf -x autofs -x overlay 2>/dev/null | while read -r fs blocks used avail _ mount; do
			case $mount in '' | *[![:print:]]*) continue ;; esac
			case $blocks in '' | *[!0-9]*) continue ;; esac
			case $avail in '' | *[!0-9]*) continue ;; esac
			printf 'attoy-disk %s %s %s\n' "$mount" "$blocks" "$avail"
		done
	fi
	printf 'gop-stats-v2 %s %s %s %s %s %s %s\n' "$busy" "$total" "$rx" "$tx" "$mt" "$ma" "$up"
}
gpu_probe
sample || exit 1
sleep 1
while :; do
	gpu_probe
	sample || sleep 1
	sleep @INTERVAL@
done
""";

    public static bool IsValidInterval(int seconds) => AllowedIntervals.Contains(seconds);

    /// <summary>Builds the shell command for an explicitly chosen sampling interval (defaults to 2s when invalid).</summary>
    public static string Build(int intervalSeconds)
    {
        if (!IsValidInterval(intervalSeconds)) intervalSeconds = 2;
        var script = ScriptTemplate.Replace("@INTERVAL@", intervalSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
        // Quote for both POSIX shells and fish login shells (fish treats backslash inside single quotes).
        var escaped = script.Replace("\\", "'\\\\'").Replace("'", "'\\''");
        return "exec /bin/sh -c '" + escaped + "'";
    }
}
