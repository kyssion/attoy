using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Attoy.Protocols.Ssh;

/// <summary>One parsed line of an OpenSSH known_hosts file.</summary>
public sealed record KnownHostEntry(
    int LineNumber,
    string RawLine,
    string? Marker,
    IReadOnlyList<string> HostPatterns,
    string KeyType,
    string KeyData,
    string? Comment,
    bool Hashed);

public sealed record KnownHostMatch(
    KnownHostStatus Status,
    string? KeyType = null,
    string? KeyData = null,
    string? Fingerprint = null);

/// <summary>
/// Manages an OpenSSH-format known_hosts file. Unknown/malformed lines and comments
/// are preserved on rewrite; matching supports plain, wildcard and hashed (|1|)
/// host patterns, @revoked and @cert-authority markers. Writes are atomic.
/// </summary>
public sealed class KnownHostsStore
{
    private readonly object _gate = new();
    private readonly string _path;

    public KnownHostsStore(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("path is required", nameof(path));
        _path = System.IO.Path.GetFullPath(path);
    }

    public string Path => _path;

    /// <summary>The token OpenSSH writes for a host: "host" or "[host]:port".</summary>
    public static string HostToken(string host, int port)
    {
        var normalized = host.Trim().Trim('[', ']').ToLowerInvariant();
        return port == 22 ? normalized : $"[{normalized}]:{port}";
    }

    public static string Fingerprint(string keyDataBase64)
    {
        try
        {
            var raw = Convert.FromBase64String(keyDataBase64);
            var hash = SHA256.HashData(raw);
            return "SHA256:" + Convert.ToBase64String(hash).TrimEnd('=');
        }
        catch (FormatException)
        {
            return "SHA256:invalid";
        }
    }

    public IReadOnlyList<KnownHostEntry> List()
    {
        lock (_gate)
        {
            return ParseLines(ReadLines()).Where(e => e is not null).Select(e => e!).ToList();
        }
    }

    /// <summary>Classifies the presented key for host:port.</summary>
    public KnownHostMatch Lookup(string host, int port, string keyType, string keyData)
    {
        lock (_gate)
        {
            var lines = ReadLines();
            var entries = ParseLines(lines);
            KnownHostEntry? changed = null;
            foreach (var entry in entries)
            {
                if (entry is null) continue;
                if (!MatchesHost(entry, host, port)) continue;
                var matchesKey = entry.KeyType == keyType && entry.KeyData == keyData;
                if (entry.Marker == "@revoked" && matchesKey)
                    return new KnownHostMatch(KnownHostStatus.Revoked, entry.KeyType, entry.KeyData, Fingerprint(entry.KeyData));
                if (entry.Marker is not null) continue;
                if (matchesKey)
                    return new KnownHostMatch(KnownHostStatus.Trusted, entry.KeyType, entry.KeyData, Fingerprint(entry.KeyData));
                if (changed is null || entry.KeyType == keyType)
                    changed = entry;
            }
            return changed is null
                ? new KnownHostMatch(KnownHostStatus.Unknown)
                : new KnownHostMatch(KnownHostStatus.Changed, changed.KeyType, changed.KeyData, Fingerprint(changed.KeyData));
        }
    }

    /// <summary>Adds or replaces the trusted key for host:port, preserving unrelated lines.</summary>
    public void Trust(string host, int port, string keyType, string keyData, string? comment = null)
    {
        if (!ValidField(keyType) || !ValidKeyData(keyData))
            throw new ArgumentException("invalid host key");
        var token = HostToken(host, port);
        lock (_gate)
        {
            var lines = ReadLines();
            var kept = new List<string>();
            foreach (var line in lines)
            {
                var parsed = ParseLine(line, kept.Count + 1);
                if (parsed is not null && parsed.Marker is null && TargetsHostExactly(parsed, host, port))
                    continue; // replace the old key(s) for this exact host entry
                kept.Add(line);
            }
            var suffix = string.IsNullOrEmpty(comment) ? "" : " " + comment.Replace('\n', ' ').Replace('\r', ' ');
            kept.Add($"{token} {keyType} {keyData}{suffix}");
            WriteLinesAtomically(kept);
        }
    }

    public bool Remove(string host, int port)
    {
        lock (_gate)
        {
            var lines = ReadLines();
            var kept = new List<string>();
            var removed = false;
            foreach (var line in lines)
            {
                var parsed = ParseLine(line, kept.Count + 1);
                if (parsed is not null && parsed.Marker is null && TargetsHostExactly(parsed, host, port))
                {
                    removed = true;
                    continue;
                }
                kept.Add(line);
            }
            if (removed) WriteLinesAtomically(kept);
            return removed;
        }
    }

    /// <summary>
    /// Removes the exact line represented by a listed entry. Unlike <see cref="Remove"/>,
    /// this also handles hashed, wildcard, negated and marked (@revoked/@cert-authority)
    /// entries; the stored line is re-checked so a stale listing never deletes the wrong line.
    /// </summary>
    public bool RemoveEntry(KnownHostEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        lock (_gate)
        {
            var lines = ReadLines();
            var index = entry.LineNumber - 1;
            if (index < 0 || index >= lines.Count || !string.Equals(lines[index], entry.RawLine, StringComparison.Ordinal))
                return false;
            lines.RemoveAt(index);
            WriteLinesAtomically(lines);
            return true;
        }
    }

    private List<string> ReadLines()
    {
        try
        {
            return File.Exists(_path)
                ? File.ReadAllLines(_path).ToList()
                : [];
        }
        catch (IOException ex)
        {
            throw new SshConnectionException($"cannot read known_hosts: {ex.Message}", ex);
        }
    }

    private void WriteLinesAtomically(IReadOnlyList<string> lines)
    {
        var dir = System.IO.Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var temp = System.IO.Path.Combine(dir ?? ".", $".known_hosts-{Guid.NewGuid():N}");
        try
        {
            File.WriteAllLines(temp, lines, new UTF8Encoding(false));
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.Move(temp, _path, overwrite: true);
        }
        catch (IOException ex)
        {
            throw new SshConnectionException($"cannot write known_hosts: {ex.Message}", ex);
        }
        finally
        {
            if (File.Exists(temp))
            {
                try { File.Delete(temp); } catch (IOException) { }
            }
        }
    }

    private static List<KnownHostEntry?> ParseLines(IReadOnlyList<string> lines)
    {
        var result = new List<KnownHostEntry?>(lines.Count);
        for (var i = 0; i < lines.Count; i++) result.Add(ParseLine(lines[i], i + 1));
        return result;
    }

    private static KnownHostEntry? ParseLine(string line, int lineNumber)
    {
        var trimmed = line.Trim();
        if (trimmed.Length == 0 || trimmed.StartsWith('#')) return null;
        var fields = trimmed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var index = 0;
        string? marker = null;
        if (fields[0].StartsWith('@'))
        {
            marker = fields[0];
            index++;
        }
        if (fields.Length < index + 3) return null;
        var patterns = fields[index].Split(',', StringSplitOptions.RemoveEmptyEntries);
        var keyType = fields[index + 1];
        var keyData = fields[index + 2];
        if (!ValidField(keyType) || !ValidKeyData(keyData)) return null;
        var comment = fields.Length > index + 3 ? string.Join(' ', fields[(index + 3)..]) : null;
        return new KnownHostEntry(lineNumber, line, marker, patterns, keyType, keyData, comment, patterns.Any(p => p.StartsWith("|1|")));
    }

    private static bool ValidField(string value) =>
        value.Length is > 0 and <= 256 && !value.Any(c => char.IsControl(c) || char.IsWhiteSpace(c));

    private static bool ValidKeyData(string value)
    {
        if (value.Length is 0 or > 16384) return false;
        try
        {
            var bytes = Convert.FromBase64String(value);
            return bytes.Length > 0;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    /// <summary>True when the entry names exactly this host token (or a hash of it), not a wildcard.</summary>
    private static bool TargetsHostExactly(KnownHostEntry entry, string host, int port)
    {
        var token = HostToken(host, port);
        foreach (var rawPattern in entry.HostPatterns)
        {
            var pattern = rawPattern.Trim();
            if (pattern.StartsWith("|1|"))
            {
                var parts = pattern.Split('|');
                if (parts.Length == 4)
                {
                    try
                    {
                        var salt = Convert.FromBase64String(parts[2]);
                        var expected = Convert.FromBase64String(parts[3]);
                        using var hmac = new HMACSHA1(salt);
                        var actual = hmac.ComputeHash(Encoding.UTF8.GetBytes(token));
                        if (CryptographicOperations.FixedTimeEquals(actual, expected)) return true;
                    }
                    catch (FormatException) { }
                }
                continue;
            }
            if (string.Equals(pattern, token, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static bool MatchesHost(KnownHostEntry entry, string host, int port)
    {
        var token = HostToken(host, port);
        var positive = false;
        var negated = false;
        foreach (var rawPattern in entry.HostPatterns)
        {
            var pattern = rawPattern.Trim();
            if (pattern.Length == 0) continue;
            var isNegation = pattern.StartsWith('!');
            if (isNegation) pattern = pattern[1..];
            if (PatternMatches(pattern, host, port, token))
            {
                if (isNegation) negated = true;
                else positive = true;
            }
        }
        return positive && !negated;
    }

    private static bool PatternMatches(string pattern, string host, int port, string token)
    {
        if (pattern.StartsWith("|1|"))
        {
            var parts = pattern.Split('|');
            if (parts.Length != 4) return false;
            try
            {
                var salt = Convert.FromBase64String(parts[2]);
                var expected = Convert.FromBase64String(parts[3]);
                using var hmac = new HMACSHA1(salt);
                var actual = hmac.ComputeHash(Encoding.UTF8.GetBytes(token));
                return CryptographicOperations.FixedTimeEquals(actual, expected);
            }
            catch (FormatException)
            {
                return false;
            }
        }
        // A bracket-less hostname pattern matches the default port form; a port-qualified pattern matches the token.
        if (pattern.Contains(':'))
            return WildcardMatch(pattern.ToLowerInvariant(), token);
        if (port != 22) return false;
        return WildcardMatch(pattern.ToLowerInvariant(), host.ToLowerInvariant());
    }

    private static bool WildcardMatch(string pattern, string candidate)
    {
        var regex = "^" + Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".") + "$";
        return Regex.IsMatch(candidate, regex, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }
}
