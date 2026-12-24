using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Attoy.Core.Json;

namespace Attoy.Core.Hosts;

public enum HostProtocol
{
    Ssh,
    Telnet,
    Serial,
    Adb,
    Local,
    Mosh,
    Et,
    Ftp,
    Rdp,
    Vnc,
    Spice,
}

public enum HostAuthMethod
{
    Auto,
    Password,
    PrivateKey,
    Agent,
    KerberosGssapi,
}

/// <summary>
/// A saved connection target. Secrets are never stored in the host record:
/// <see cref="CredentialId"/> and <see cref="LoginCredentialId"/> reference vault entries.
/// </summary>
public sealed record Host
{
    public const int CurrentModelVersion = 1;

    public int Version { get; init; } = CurrentModelVersion;
    public string Id { get; init; } = "";
    public string Label { get; init; } = "";
    public HostProtocol Protocol { get; init; } = HostProtocol.Ssh;
    public string Address { get; init; } = "";
    public int Port { get; init; } = HostDefaults.DefaultPort(HostProtocol.Ssh);
    public string User { get; init; } = "";
    public string Group { get; init; } = "";
    public IReadOnlyList<string> Tags { get; init; } = [];
    public string? Color { get; init; }
    public string? Icon { get; init; }
    public string Notes { get; init; } = "";
    public HostAuthMethod AuthMethod { get; init; } = HostAuthMethod.Auto;
    /// <summary>Path on this computer to a private key; the key itself stays in the vault or file.</summary>
    public string? IdentityFile { get; init; }
    /// <summary>Vault credential reference for SSH/server login (password, key passphrase or OTP).</summary>
    public string? CredentialId { get; init; }
    /// <summary>Vault credential reference for answers to the host's login-after-command prompts (su/enable/super).</summary>
    public string? LoginCredentialId { get; init; }
    public string? JumpHostId { get; init; }
    public string? ProxyProfileId { get; init; }
    public string? StartFolder { get; init; }
    public IReadOnlyDictionary<string, string> Environment { get; init; } = new Dictionary<string, string>();
    public string? LoginCommand { get; init; }
    public string? Encoding { get; init; }
    public int? KeepAliveSeconds { get; init; }
    public int? KeepAliveCountMax { get; init; }
    public bool? IdentitiesOnly { get; init; }
    public bool X11Forwarding { get; init; }
    public bool AgentForwarding { get; init; }
    public bool AllowMcpConnect { get; init; }
    public bool MoshEnabled { get; init; }
}

public static class HostDefaults
{
    public static int DefaultPort(HostProtocol protocol) => protocol switch
    {
        HostProtocol.Ssh => 22,
        HostProtocol.Telnet => 23,
        HostProtocol.Rdp => 3389,
        HostProtocol.Vnc => 5900,
        HostProtocol.Spice => 5930,
        HostProtocol.Et => 2022,
        HostProtocol.Ftp => 21,
        _ => 0,
    };
}

public static class HostId
{
    public const string Prefix = "host_";

    /// <summary>
    /// Stable catalog id derived from where the host connects, so two devices that add
    /// the same target produce the same record key and merge into one host.
    /// </summary>
    public static string Create(HostProtocol protocol, string address, int port, string user)
    {
        var canonical = $"{protocol.ToString().ToLowerInvariant()}|{address.Trim().ToLowerInvariant()}|{port}|{user.Trim()}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        return Prefix + Convert.ToHexString(hash.AsSpan(0, 6)).ToLowerInvariant();
    }

    public static string NewRandom() => Prefix + Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();
}

public sealed class HostValidationException : Exception
{
    public HostValidationException(IReadOnlyList<string> errors)
        : base("invalid host: " + string.Join("; ", errors))
    {
        Errors = errors;
    }

    public IReadOnlyList<string> Errors { get; }
}

public sealed class HostNotFoundException : Exception
{
    public HostNotFoundException(string id) : base($"host not found: {id}") { }
}

public sealed class HostAlreadyExistsException : Exception
{
    public HostAlreadyExistsException(string id) : base($"host already exists: {id}") { }
}

/// <summary>Validation and normalization for host records (mirrors Motty host form limits).</summary>
public static class HostValidator
{
    public const int MaxLabelLength = 256;
    public const int MaxAddressLength = 512;
    public const int MaxNotesLength = 2000;
    public const int MaxGroupLength = 1024;
    public const int MaxTagLength = 64;
    public const int MaxTags = 64;

    public static IReadOnlyList<string> Validate(Host host)
    {
        var errors = new List<string>();
        if (host.Version != Host.CurrentModelVersion)
            errors.Add($"unsupported host version {host.Version}");
        if (host.Label is null || host.Label.Trim().Length == 0) errors.Add("label is required");
        else
        {
            if (host.Label.Length > MaxLabelLength) errors.Add($"label must be at most {MaxLabelLength} characters");
            if (HasControl(host.Label)) errors.Add("label cannot contain control characters");
        }

        if (host.Address is null) errors.Add("address is required");
        else
        {
            if (host.Address.Length > MaxAddressLength) errors.Add($"address must be at most {MaxAddressLength} characters");
            if (host.Address.Any(char.IsWhiteSpace) || HasControl(host.Address)) errors.Add("address cannot contain whitespace or control characters");
            if (host.Protocol != HostProtocol.Local && host.Address.Trim().Length == 0)
                errors.Add("address is required for this protocol");
        }

        if (host.Port < 1 || host.Port > 65535) errors.Add("port must be between 1 and 65535");

        if (host.User is null) errors.Add("user cannot be null");
        else
        {
            if (host.User.Length > 256) errors.Add("user must be at most 256 characters");
            if (HasControl(host.User) || host.User.Any(char.IsWhiteSpace)) errors.Add("user cannot contain whitespace or control characters");
        }

        if (host.Notes is null) errors.Add("notes cannot be null");
        else
        {
            if (host.Notes.Length > MaxNotesLength) errors.Add($"notes must be at most {MaxNotesLength} characters");
            if (HasControl(host.Notes)) errors.Add("notes cannot contain control characters");
        }

        if (host.Group is null) errors.Add("group cannot be null");
        else
        {
            if (host.Group.Length > MaxGroupLength) errors.Add($"group must be at most {MaxGroupLength} characters");
            if (HasControl(host.Group)) errors.Add("group cannot contain control characters");
        }

        if (host.Tags is null) errors.Add("tags cannot be null");
        else
        {
            if (host.Tags.Count > MaxTags) errors.Add($"at most {MaxTags} tags are allowed");
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var tag in host.Tags)
            {
                if (string.IsNullOrWhiteSpace(tag) || tag.Length > MaxTagLength) errors.Add("each tag must be 1..64 visible characters");
                else if (HasControl(tag)) errors.Add("tags cannot contain control characters");
                else if (!seen.Add(tag)) errors.Add($"duplicate tag: {tag}");
            }
        }

        if (host.Environment is null) errors.Add("environment cannot be null");
        else
        {
            foreach (var (name, value) in host.Environment)
            {
                if (!IsValidEnvName(name)) errors.Add($"invalid environment variable name: {name}");
                if (value is null || HasControl(value)) errors.Add($"invalid environment value for {name}");
                if (value is not null && value.Length > 4096) errors.Add($"environment value for {name} is too long");
            }
        }

        if (host.LoginCommand is not null)
        {
            if (host.LoginCommand.Length > 1000) errors.Add("login command must be at most 1000 characters");
            if (HasControl(host.LoginCommand.Replace("\n", "", StringComparison.Ordinal).Replace("\r", "", StringComparison.Ordinal)))
                errors.Add("login command contains invalid control characters");
        }

        if (host.IdentityFile is not null && (host.IdentityFile.Length > 4096 || HasControl(host.IdentityFile)))
            errors.Add("identity file path is invalid");
        if (host.StartFolder is not null && (host.StartFolder.Length > 4096 || HasControl(host.StartFolder)))
            errors.Add("start folder is invalid");
        if (host.JumpHostId is not null && host.JumpHostId.Length > 256)
            errors.Add("jump host id is invalid");
        if (host.ProxyProfileId is not null && host.ProxyProfileId.Length > 256)
            errors.Add("proxy profile id is invalid");
        if (host.Encoding is not null && (host.Encoding.Length > 64 || HasControl(host.Encoding)))
            errors.Add("encoding is invalid");
        if (host.KeepAliveSeconds is < 0 or > 86400) errors.Add("keepalive interval must be 0..86400 seconds");
        if (host.KeepAliveCountMax is < 0 or > 100) errors.Add("keepalive count must be 0..100");

        return errors;
    }

    /// <summary>Returns a normalized copy (trimmed label/address/user/group/tags).</summary>
    public static Host Normalize(Host host)
    {
        var tags = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tag in host.Tags ?? [])
        {
            var trimmed = (tag ?? string.Empty).Trim();
            if (trimmed.Length > 0 && seen.Add(trimmed)) tags.Add(trimmed);
        }
        return host with
        {
            Label = (host.Label ?? string.Empty).Trim(),
            Address = (host.Address ?? string.Empty).Trim(),
            User = (host.User ?? string.Empty).Trim(),
            Group = NormalizeGroup(host.Group),
            Notes = host.Notes ?? string.Empty,
            Tags = tags,
            Environment = new Dictionary<string, string>(host.Environment ?? new Dictionary<string, string>(), StringComparer.Ordinal),
        };
    }

    public static string NormalizeGroup(string? group)
    {
        if (string.IsNullOrWhiteSpace(group)) return string.Empty;
        var parts = group.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return string.Join("/", parts);
    }

    public static bool IsValidEnvName(string name) =>
        !string.IsNullOrEmpty(name) &&
        (char.IsAsciiLetter(name[0]) || name[0] == '_') &&
        name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    private static bool HasControl(string text) => text.Any(char.IsControl);
}

public interface IHostCatalog
{
    IReadOnlyList<Host> List();
    Host? Get(string id);
    /// <summary>Opaque revision of the stored record, used to guard a later update.</summary>
    byte[]? GetRevision(string id);
    Host Add(Host host);
    /// <summary>Updates using the current stored revision (convenience; callers with a stale form should pass the revision they read).</summary>
    Host Update(Host host);
    Host Update(Host host, byte[] expectedPayload);
    void Delete(string id);
}
