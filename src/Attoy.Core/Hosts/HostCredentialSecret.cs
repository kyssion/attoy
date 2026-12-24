using System.Text.Json;
using Attoy.Core.Json;

namespace Attoy.Core.Hosts;

/// <summary>Secret payload stored in the vault for one saved host (never written to the host record).</summary>
public sealed record HostCredentialSecret(string? Password = null, string? Passphrase = null, string? OtpSecret = null)
{
    public static string VaultName(string hostId) => "host:" + hostId;

    public static string Serialize(HostCredentialSecret secret) =>
        JsonSerializer.Serialize(secret, AttoyJson.Options);

    public static HostCredentialSecret? TryParse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            return JsonSerializer.Deserialize<HostCredentialSecret>(json, AttoyJson.Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
