using System.Runtime.InteropServices;
using System.Text;
using Attoy.Core.Hosts;

namespace Attoy.App.Services;

/// <summary>Builds a redacted local diagnostics report. Never includes secrets or terminal output.</summary>
public static class DiagnosticsService
{
    public static string CreateReport(AppServices services, IEnumerable<string>? recentLogs = null, int maxLogLines = 200)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Attoy Diagnostics Report");
        sb.AppendLine("Generated(UTC): " + DateTimeOffset.UtcNow.ToString("O"));
        sb.AppendLine("Version: " + AppVersion.Value);
        sb.AppendLine("OS: " + RuntimeInformation.OSDescription + " (" + RuntimeInformation.OSArchitecture + ")");
        sb.AppendLine("Runtime: .NET " + Environment.Version);
        sb.AppendLine("DataDirectory: " + services.DataDirectory);
        sb.AppendLine("LogFile: " + (AppLog.LogFilePath ?? "(not initialized)"));
        sb.AppendLine();

        AppendStoreSummary(sb, services);
        AppendVaultSummary(sb, services);
        AppendDomainSummary(sb, services);

        sb.AppendLine();
        sb.AppendLine("Recent log lines (redacted):");
        var lines = recentLogs?.ToList() ?? AppLog.ReadRecent(maxLogLines);
        if (lines.Count == 0)
        {
            sb.AppendLine("(none)");
        }
        else
        {
            foreach (var line in lines.TakeLast(maxLogLines))
                sb.AppendLine(AppLog.Redact(line));
        }
        return sb.ToString();
    }

    public static string WriteReport(AppServices services, string? directory = null)
    {
        var targetDir = directory ?? Path.Combine(services.DataDirectory, "diagnostics");
        Directory.CreateDirectory(targetDir);
        var path = Path.Combine(targetDir, $"attoy-diagnostics-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}.txt");
        File.WriteAllText(path, CreateReport(services), Encoding.UTF8);
        AppLog.Info("diagnostics", $"report exported to {path}");
        return path;
    }

    private static void AppendStoreSummary(StringBuilder sb, AppServices services)
    {
        try
        {
            var all = services.Store.Records();
            var live = all.Count(r => !r.Deleted);
            var tombstones = all.Count(r => r.Deleted);
            sb.AppendLine($"Config: live={live}, tombstones={tombstones}, dataVersion={services.Store.DataVersion()}");
            var kinds = all.Where(r => !r.Deleted)
                .GroupBy(r => r.Kind)
                .OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => $"{g.Key}={g.Count()}");
            sb.AppendLine("Record kinds: " + (string.IsNullOrEmpty(string.Join(", ", kinds)) ? "(none)" : string.Join(", ", kinds)));
        }
        catch (Exception ex)
        {
            sb.AppendLine("Config: unavailable (" + ex.GetType().Name + ": " + ex.Message + ")");
        }
    }

    private static void AppendVaultSummary(StringBuilder sb, AppServices services)
    {
        if (services.Vault is null)
        {
            sb.AppendLine("Vault: unavailable" + (services.VaultError is null ? string.Empty : " (" + services.VaultError + ")"));
            return;
        }
        var vault = services.Vault;
        sb.AppendLine($"Vault: unlocked={vault.IsUnlocked}, masterPassword={vault.HasMasterPassword}, secrets={(vault.IsUnlocked ? vault.ListNames().Count.ToString() : "locked")}");
    }

    private static void AppendDomainSummary(StringBuilder sb, AppServices services)
    {
        var hosts = services.Hosts.List();
        var ssh = hosts.Count(h => h.Protocol == HostProtocol.Ssh);
        var other = hosts.Count - ssh;
        sb.AppendLine($"Hosts: total={hosts.Count}, ssh={ssh}, otherProtocols={other}");
        sb.AppendLine($"Forwards: {services.Forwards.List().Count}");
        sb.AppendLine($"JumpRoutes: {services.JumpRoutes.List().Count}");
        sb.AppendLine($"ProxyProfiles: {services.ProxyProfiles.List().Count}");
        sb.AppendLine($"KeychainEntries: {services.Keychain.List().Count}");
        sb.AppendLine($"Settings: registered={services.Settings.Registry.All.Count}");
    }
}
