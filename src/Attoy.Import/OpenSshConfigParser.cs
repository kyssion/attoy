using System.Text;
using Attoy.Core.Hosts;
using Attoy.Core.I18n;

namespace Attoy.Import;

/// <summary>Reads OpenSSH client config Host blocks into Attoy hosts.</summary>
public sealed class OpenSshConfigParser : IHostImporter
{
    public string Id => "openssh";
    public string DisplayName => "OpenSSH config";

    public HostImportParseResult Parse(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("OpenSSH config not found", path);
        return ParseText(ImportUtil.ReadAllText(path), path);
    }

    public static HostImportParseResult ParseText(string text, string source = "config")
    {
        var entries = new List<ImportedHostEntry>();
        var warnings = new List<string>();
        var skipped = 0;
        var blocks = ParseBlocks(text, out var topLevelOptions);
        foreach (var (aliases, options) in blocks)
        {
            var literalAliases = aliases.Where(alias => alias.Length > 0 && !alias.Contains('*') && !alias.Contains('?') && !alias.StartsWith('!')).ToList();
            if (literalAliases.Count == 0) { skipped++; continue; }
            var alias = literalAliases[0];
            var hostname = Value(options, "hostname") ?? alias;
            var user = Value(options, "user") ?? string.Empty;
            var port = ImportUtil.ParsePort(Value(options, "port"), 22);
            // Git service blocks are preserved in place by the sync and are not turned into SSH hosts by default.
            if (string.Equals(user, "git", StringComparison.OrdinalIgnoreCase) ||
                IsGitHost(hostname))
            {
                warnings.Add(Localization.FormatCurrent("i18n.import.openssh.git_block_skipped", alias));
                skipped++;
                continue;
            }
            var identity = Value(options, "identityfile");
            var proxyJump = Value(options, "proxyjump");
            var host = new Host
            {
                Label = ImportUtil.Clean(alias, HostValidator.MaxLabelLength),
                Protocol = HostProtocol.Ssh,
                Address = ImportUtil.Clean(hostname, HostValidator.MaxAddressLength),
                Port = port,
                User = ImportUtil.Clean(user, 128),
                IdentityFile = ImportUtil.NullIfEmpty(ImportUtil.ExpandHome(identity)),
                ProxyCommand = ImportUtil.NullIfEmpty(Value(options, "proxycommand")),
                KeepAliveSeconds = int.TryParse(Value(options, "serveraliveinterval"), out var interval) ? interval : null,
                KeepAliveCountMax = int.TryParse(Value(options, "serveralivecountmax"), out var count) ? count : null,
                IdentitiesOnly = ImportUtil.ParseBool(Value(options, "identitiesonly")),
                X11Forwarding = ImportUtil.ParseBool(Value(options, "forwardx11")) == true,
                AgentForwarding = ImportUtil.ParseBool(Value(options, "forwardagent")) == true,
                Environment = ImportUtil.ParseSetEnv(Value(options, "setenv")),
                Notes = "Imported from OpenSSH config",
            };
            var jumpAlias = string.IsNullOrWhiteSpace(proxyJump)
                ? null
                : proxyJump.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
            entries.Add(new ImportedHostEntry(host, source, jumpAlias));
        }
        // Top-level options before any Host block are defaults; only use them to fill gaps.
        if (entries.Count == 0 && topLevelOptions.Count > 0)
            warnings.Add(Localization.TCurrent("i18n.import.openssh.no_host_blocks"));
        return new HostImportParseResult(entries, warnings, skipped);
    }

    /// <summary>Parses one or more consecutive Host blocks into option dictionaries (lower-case keys).</summary>
    public static List<(List<string> Aliases, Dictionary<string, List<string>> Options)> ParseBlocks(string text, out Dictionary<string, List<string>> topLevel)
    {
        var blocks = new List<(List<string>, Dictionary<string, List<string>>)>();
        topLevel = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        List<string>? aliases = null;
        Dictionary<string, List<string>>? options = null;
        foreach (var raw in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var (keyword, value) = SplitDirective(line);
            var key = keyword.ToLowerInvariant();
            if (key == "host")
            {
                aliases = value.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries).ToList();
                options = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
                blocks.Add((aliases, options));
                continue;
            }
            if (key is "match" or "include") continue;
            var target = options ?? topLevel;
            if (!target.TryGetValue(key, out var list)) target[key] = list = [];
            list.Add(value);
        }
        return blocks;
    }

    public static (string Keyword, string Value) SplitDirective(string line)
    {
        var idx = line.IndexOfAny([' ', '\t', '=']);
        if (idx < 0) return (line, string.Empty);
        var keyword = line[..idx];
        var rest = line[(idx + 1)..].TrimStart();
        if (rest.StartsWith('=')) rest = rest[1..].TrimStart();
        return (keyword, rest);
    }

    /// <summary>Returns the effective (first) value for an option; OpenSSH uses first-match-wins.</summary>
    public static string? Value(Dictionary<string, List<string>> options, string key) =>
        options.TryGetValue(key, out var list) && list.Count > 0 ? list[0].Trim() : null;

    public static string? RemoveQuotes(string? value)
    {
        if (value is null) return null;
        var trimmed = value.Trim();
        if (trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[^1] == '"') return trimmed[1..^1];
        return trimmed;
    }

    private static bool IsGitHost(string hostname)
    {
        var value = hostname.Trim().ToLowerInvariant();
        return value is "github.com" or "gitlab.com" or "bitbucket.org" or "codeberg.org" ||
               value.EndsWith(".github.com", StringComparison.Ordinal);
    }
}
