using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Attoy.Core.Json;
using Attoy.Core.I18n;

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

public enum HostFileProtocol
{
    Auto,
    Sftp,
    Scp,
}

public enum HostAuthMethod
{
    Auto,
    Password,
    PrivateKey,
    Agent,
    KerberosGssapi,
}

/// <summary>One ordered expect/send automation step after the shell starts. Send may contain {password}.</summary>
public sealed record HostLoginStep(string Expect, string Send);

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
    public string? ProxyCommand { get; init; }
    public string? StartFolder { get; init; }
    public IReadOnlyDictionary<string, string> Environment { get; init; } = new Dictionary<string, string>();
    public string? LoginCommand { get; init; }
    public IReadOnlyList<HostLoginStep> LoginSteps { get; init; } = [];
    public string? Encoding { get; init; }
    public int? KeepAliveSeconds { get; init; }
    public int? KeepAliveCountMax { get; init; }
    public bool? IdentitiesOnly { get; init; }
    public bool X11Forwarding { get; init; }
    public bool AgentForwarding { get; init; }
    public bool AllowMcpConnect { get; init; }
    public bool MoshEnabled { get; init; }
    public bool AutoReconnect { get; init; }
    /// <summary>Optional per-host override for automatic link detection (null = follow global setting).</summary>
    public bool? AutoLinksOverride { get; init; }
    /// <summary>Optional per-host override for SIXEL advertising/decoding (null = follow global setting).</summary>
    public bool? SixelEnabledOverride { get; init; }
    /// <summary>File transfer protocol preference: Auto tries SFTP then falls back to SCP.</summary>
    public HostFileProtocol FileProtocol { get; init; } = HostFileProtocol.Auto;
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
    public const int MaxLoginSteps = 32;
    public const int MaxLoginStepExpectLength = 256;
    public const int MaxLoginStepSendLength = 1024;

    public static IReadOnlyList<string> Validate(Host host)
    {
        var errors = new List<string>();
        if (host.Version != Host.CurrentModelVersion)
            errors.Add(Localization.FormatCurrent("i18n.core.host.unsupported_version_format", host.Version));
        if (host.Label is null || host.Label.Trim().Length == 0) errors.Add(Localization.TCurrent("i18n.core.common.name_required"));
        else
        {
            if (host.Label.Length > MaxLabelLength) errors.Add(Localization.FormatCurrent("i18n.core.host.label_too_long", MaxLabelLength));
            if (HasControl(host.Label)) errors.Add(Localization.TCurrent("i18n.core.host.label_control_chars"));
        }

        if (host.Address is null) errors.Add(Localization.TCurrent("i18n.core.host.address_required"));
        else
        {
            if (host.Address.Length > MaxAddressLength) errors.Add(Localization.FormatCurrent("i18n.core.host.address_too_long", MaxAddressLength));
            if (host.Address.Any(char.IsWhiteSpace) || HasControl(host.Address)) errors.Add(Localization.TCurrent("i18n.core.host.address_invalid_chars"));
            if (host.Protocol != HostProtocol.Local && host.Address.Trim().Length == 0)
                errors.Add(Localization.TCurrent("i18n.core.host.address_required_for_protocol"));
        }

        if (host.Port < 1 || host.Port > 65535) errors.Add(Localization.TCurrent("i18n.core.host.port_range"));

        if (host.User is null) errors.Add(Localization.TCurrent("i18n.core.host.user_required"));
        else
        {
            if (host.User.Length > 256) errors.Add(Localization.TCurrent("i18n.core.host.user_too_long"));
            if (HasControl(host.User) || host.User.Any(char.IsWhiteSpace)) errors.Add(Localization.TCurrent("i18n.core.host.user_invalid_chars"));
        }

        if (host.Notes is null) errors.Add(Localization.TCurrent("i18n.core.host.notes_required"));
        else
        {
            if (host.Notes.Length > MaxNotesLength) errors.Add(Localization.FormatCurrent("i18n.core.host.notes_too_long", MaxNotesLength));
            if (HasControl(host.Notes)) errors.Add(Localization.TCurrent("i18n.core.host.notes_control_chars"));
        }

        if (host.Group is null) errors.Add(Localization.TCurrent("i18n.core.host.group_required"));
        else
        {
            if (host.Group.Length > MaxGroupLength) errors.Add(Localization.FormatCurrent("i18n.core.host.group_too_long", MaxGroupLength));
            if (HasControl(host.Group)) errors.Add(Localization.TCurrent("i18n.core.host.group_control_chars"));
        }

        if (host.Tags is null) errors.Add(Localization.TCurrent("i18n.core.host.tags_required"));
        else
        {
            if (host.Tags.Count > MaxTags) errors.Add(Localization.FormatCurrent("i18n.core.host.tags_max", MaxTags));
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var tag in host.Tags)
            {
                if (string.IsNullOrWhiteSpace(tag) || tag.Length > MaxTagLength) errors.Add(Localization.TCurrent("i18n.core.host.tag_invalid"));
                else if (HasControl(tag)) errors.Add(Localization.TCurrent("i18n.core.host.tag_control_chars"));
                else if (!seen.Add(tag)) errors.Add(Localization.FormatCurrent("i18n.core.host.tag_duplicate", tag));
            }
        }

        if (host.Environment is null) errors.Add(Localization.TCurrent("i18n.core.host.env_required"));
        else
        {
            foreach (var (name, value) in host.Environment)
            {
                if (!IsValidEnvName(name)) errors.Add(Localization.FormatCurrent("i18n.core.host.env_name_invalid", name));
                if (value is null || HasControl(value)) errors.Add(Localization.FormatCurrent("i18n.core.host.env_value_invalid", name));
                if (value is not null && value.Length > 4096) errors.Add(Localization.FormatCurrent("i18n.core.host.env_value_too_long", name));
            }
        }

        if (host.LoginCommand is not null)
        {
            if (host.LoginCommand.Length > 1000) errors.Add(Localization.TCurrent("i18n.core.host.login_command_too_long"));
            if (HasControl(host.LoginCommand.Replace("\n", "", StringComparison.Ordinal).Replace("\r", "", StringComparison.Ordinal)))
                errors.Add(Localization.TCurrent("i18n.core.host.login_command_control_chars"));
        }

        if (host.LoginSteps is null) errors.Add(Localization.TCurrent("i18n.core.host.login_steps_required"));
        else
        {
            if (host.LoginSteps.Count > MaxLoginSteps) errors.Add(Localization.FormatCurrent("i18n.core.host.login_steps_max", MaxLoginSteps));
            foreach (var step in host.LoginSteps)
            {
                if (step is null) { errors.Add(Localization.TCurrent("i18n.core.host.login_step_null")); continue; }
                var expect = step.Expect ?? string.Empty;
                var send = step.Send ?? string.Empty;
                if (expect.Trim().Length == 0) errors.Add(Localization.TCurrent("i18n.core.host.login_step_expect_required"));
                else if (expect.Length > MaxLoginStepExpectLength)
                    errors.Add(Localization.FormatCurrent("i18n.core.host.login_step_expect_too_long", MaxLoginStepExpectLength));
                if (HasControl(expect)) errors.Add(Localization.TCurrent("i18n.core.host.login_step_expect_control_chars"));
                if (send.Length > MaxLoginStepSendLength)
                    errors.Add(Localization.FormatCurrent("i18n.core.host.login_step_send_too_long", MaxLoginStepSendLength));
                if (HasControl(send)) errors.Add(Localization.TCurrent("i18n.core.host.login_step_send_control_chars"));
            }
        }

        if (host.IdentityFile is not null && (host.IdentityFile.Length > 4096 || HasControl(host.IdentityFile)))
            errors.Add(Localization.TCurrent("i18n.core.host.identity_file_invalid"));
        if (host.StartFolder is not null && (host.StartFolder.Length > 4096 || HasControl(host.StartFolder)))
            errors.Add(Localization.TCurrent("i18n.core.host.start_folder_invalid"));
        if (host.JumpHostId is not null && host.JumpHostId.Length > 256)
            errors.Add(Localization.TCurrent("i18n.core.host.jump_host_id_invalid"));
        if (host.ProxyProfileId is not null && host.ProxyProfileId.Length > 256)
            errors.Add(Localization.TCurrent("i18n.core.host.proxy_profile_id_invalid"));
        if (host.ProxyCommand is not null &&
            (host.ProxyCommand.Length > 2048 || HasControl(host.ProxyCommand)))
            errors.Add(Localization.TCurrent("i18n.core.host.proxy_command_invalid"));
        if (host.Encoding is not null && (host.Encoding.Length > 64 || HasControl(host.Encoding)))
            errors.Add(Localization.TCurrent("i18n.core.host.encoding_invalid"));
        if (host.KeepAliveSeconds is < 0 or > 86400) errors.Add(Localization.TCurrent("i18n.core.host.keepalive_interval_range"));
        if (host.KeepAliveCountMax is < 0 or > 100) errors.Add(Localization.TCurrent("i18n.core.host.keepalive_count_range"));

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
            LoginSteps = (host.LoginSteps ?? []).Select(step => new HostLoginStep(
                (step.Expect ?? string.Empty).Trim(), (step.Send ?? string.Empty).Trim())).ToList(),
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
