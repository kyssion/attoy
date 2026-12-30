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
            errors.Add($"不支持的主机版本：{host.Version}");
        if (host.Label is null || host.Label.Trim().Length == 0) errors.Add("名称不能为空");
        else
        {
            if (host.Label.Length > MaxLabelLength) errors.Add($"名称不能超过 {MaxLabelLength} 个字符");
            if (HasControl(host.Label)) errors.Add("名称不能包含控制字符");
        }

        if (host.Address is null) errors.Add("地址不能为空");
        else
        {
            if (host.Address.Length > MaxAddressLength) errors.Add($"地址不能超过 {MaxAddressLength} 个字符");
            if (host.Address.Any(char.IsWhiteSpace) || HasControl(host.Address)) errors.Add("地址不能包含空白或控制字符");
            if (host.Protocol != HostProtocol.Local && host.Address.Trim().Length == 0)
                errors.Add("此协议需要填写地址");
        }

        if (host.Port < 1 || host.Port > 65535) errors.Add("端口必须在 1–65535 之间");

        if (host.User is null) errors.Add("用户名不能为空值");
        else
        {
            if (host.User.Length > 256) errors.Add("用户名不能超过 256 个字符");
            if (HasControl(host.User) || host.User.Any(char.IsWhiteSpace)) errors.Add("用户名不能包含空白或控制字符");
        }

        if (host.Notes is null) errors.Add("备注不能为空值");
        else
        {
            if (host.Notes.Length > MaxNotesLength) errors.Add($"备注不能超过 {MaxNotesLength} 个字符");
            if (HasControl(host.Notes)) errors.Add("备注不能包含控制字符");
        }

        if (host.Group is null) errors.Add("分组不能为空值");
        else
        {
            if (host.Group.Length > MaxGroupLength) errors.Add($"分组不能超过 {MaxGroupLength} 个字符");
            if (HasControl(host.Group)) errors.Add("分组不能包含控制字符");
        }

        if (host.Tags is null) errors.Add("标签不能为空值");
        else
        {
            if (host.Tags.Count > MaxTags) errors.Add($"最多允许 {MaxTags} 个标签");
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var tag in host.Tags)
            {
                if (string.IsNullOrWhiteSpace(tag) || tag.Length > MaxTagLength) errors.Add("每个标签需为 1–64 个可见字符");
                else if (HasControl(tag)) errors.Add("标签不能包含控制字符");
                else if (!seen.Add(tag)) errors.Add($"标签重复：{tag}");
            }
        }

        if (host.Environment is null) errors.Add("环境变量不能为空值");
        else
        {
            foreach (var (name, value) in host.Environment)
            {
                if (!IsValidEnvName(name)) errors.Add($"环境变量名无效：{name}");
                if (value is null || HasControl(value)) errors.Add($"环境变量 {name} 的值无效");
                if (value is not null && value.Length > 4096) errors.Add($"环境变量 {name} 的值过长");
            }
        }

        if (host.LoginCommand is not null)
        {
            if (host.LoginCommand.Length > 1000) errors.Add("登录后命令不能超过 1000 个字符");
            if (HasControl(host.LoginCommand.Replace("\n", "", StringComparison.Ordinal).Replace("\r", "", StringComparison.Ordinal)))
                errors.Add("登录后命令包含无效控制字符");
        }

        if (host.LoginSteps is null) errors.Add("登录步骤不能为空值");
        else
        {
            if (host.LoginSteps.Count > MaxLoginSteps) errors.Add($"登录步骤最多允许 {MaxLoginSteps} 条");
            foreach (var step in host.LoginSteps)
            {
                if (step is null) { errors.Add("登录步骤不能包含空项"); continue; }
                var expect = step.Expect ?? string.Empty;
                var send = step.Send ?? string.Empty;
                if (expect.Trim().Length == 0) errors.Add("登录步骤的期望文本不能为空");
                else if (expect.Length > MaxLoginStepExpectLength)
                    errors.Add($"登录步骤期望文本不能超过 {MaxLoginStepExpectLength} 个字符");
                if (HasControl(expect)) errors.Add("登录步骤期望文本不能包含控制字符");
                if (send.Length > MaxLoginStepSendLength)
                    errors.Add($"登录步骤发送内容不能超过 {MaxLoginStepSendLength} 个字符");
                if (HasControl(send)) errors.Add("登录步骤发送内容不能包含控制字符");
            }
        }

        if (host.IdentityFile is not null && (host.IdentityFile.Length > 4096 || HasControl(host.IdentityFile)))
            errors.Add("私钥文件路径无效");
        if (host.StartFolder is not null && (host.StartFolder.Length > 4096 || HasControl(host.StartFolder)))
            errors.Add("起始目录无效");
        if (host.JumpHostId is not null && host.JumpHostId.Length > 256)
            errors.Add("跳板主机 ID 无效");
        if (host.ProxyProfileId is not null && host.ProxyProfileId.Length > 256)
            errors.Add("代理配置 ID 无效");
        if (host.ProxyCommand is not null &&
            (host.ProxyCommand.Length > 2048 || HasControl(host.ProxyCommand)))
            errors.Add("ProxyCommand 无效或过长");
        if (host.Encoding is not null && (host.Encoding.Length > 64 || HasControl(host.Encoding)))
            errors.Add("编码无效");
        if (host.KeepAliveSeconds is < 0 or > 86400) errors.Add("保活间隔必须为 0–86400 秒");
        if (host.KeepAliveCountMax is < 0 or > 100) errors.Add("保活次数必须为 0–100");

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
