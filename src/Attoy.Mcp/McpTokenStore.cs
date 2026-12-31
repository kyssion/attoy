using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Attoy.Core.Json;
using Attoy.Core.I18n;

namespace Attoy.Mcp;

public sealed record McpNamedToken(
    string Id,
    string Name,
    string TokenHash,
    McpAccessLevel AccessLevel,
    DateTimeOffset CreatedAt);

public sealed record McpNamedTokenCreated(McpNamedToken Token, string Plaintext);

/// <summary>
/// Local store for named MCP bearer tokens. Only SHA-256 hashes are persisted in
/// `mcp-tokens.json` (0600, atomic write); plaintext is returned once on creation.
/// </summary>
public sealed class McpTokenStore
{
    public const int MaxTokens = 32;
    private readonly string _path;
    private readonly object _sync = new();

    public McpTokenStore(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("token store path is required", nameof(path));
        _path = Path.GetFullPath(path);
    }

    public string FilePath => _path;

    public IReadOnlyList<McpNamedToken> List()
    {
        lock (_sync) return ReadLocked().OrderByDescending(t => t.CreatedAt).ToList();
    }

    public McpNamedTokenCreated Create(string name, McpAccessLevel accessLevel, string? plaintextToken = null)
    {
        var trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length is < 1 or > 128 || trimmed.Any(char.IsControl))
            throw new ArgumentException(Localization.TCurrent("i18n.mcp.token.name_invalid"), nameof(name));
        var plaintext = string.IsNullOrWhiteSpace(plaintextToken) ? NewToken() : plaintextToken.Trim();
        if (plaintext.Length < 16) throw new ArgumentException(Localization.TCurrent("i18n.mcp.token.too_short"), nameof(plaintextToken));
        lock (_sync)
        {
            var list = ReadLocked();
            if (list.Count >= MaxTokens) throw new InvalidOperationException(Localization.FormatCurrent("i18n.mcp.token.limit_reached", MaxTokens));
            var token = new McpNamedToken("mcptok_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant(),
                trimmed, Hash(plaintext), accessLevel, DateTimeOffset.UtcNow);
            list.Add(token);
            WriteLocked(list);
            return new McpNamedTokenCreated(token, plaintext);
        }
    }

    public McpNamedToken? Authenticate(string? plaintextToken)
    {
        if (string.IsNullOrWhiteSpace(plaintextToken)) return null;
        var hash = Hash(plaintextToken.Trim());
        var hashBytes = Encoding.ASCII.GetBytes(hash);
        foreach (var token in List())
        {
            var candidate = Encoding.ASCII.GetBytes(token.TokenHash);
            if (candidate.Length == hashBytes.Length && CryptographicOperations.FixedTimeEquals(candidate, hashBytes))
                return token;
        }
        return null;
    }

    public bool Revoke(string id)
    {
        lock (_sync)
        {
            var list = ReadLocked();
            var removed = list.RemoveAll(t => string.Equals(t.Id, id, StringComparison.Ordinal)) > 0;
            if (removed) WriteLocked(list);
            return removed;
        }
    }

    private static string Hash(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();

    private static string NewToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_').TrimEnd('=');
    }

    private List<McpNamedToken> ReadLocked()
    {
        if (!File.Exists(_path)) return [];
        try
        {
            var bytes = File.ReadAllBytes(_path);
            if (bytes.Length == 0) return [];
            var list = JsonSerializer.Deserialize<List<McpNamedToken>>(bytes, AttoyJson.Options);
            return list?.Where(t => t is not null && !string.IsNullOrWhiteSpace(t.Id) && !string.IsNullOrWhiteSpace(t.TokenHash)).ToList() ?? [];
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private void WriteLocked(List<McpNamedToken> list)
    {
        var dir = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(list, AttoyJson.Options);
        var temp = _path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(temp, bytes);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.Move(temp, _path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}
