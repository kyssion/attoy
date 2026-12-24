using Attoy.Core.Hosts;

namespace Attoy.Tests.Hosts;

[TestClass]
public sealed class HostCredentialSecretTests
{
    [TestMethod]
    public void Serializes_round_trips_and_handles_invalid_json()
    {
        var secret = new HostCredentialSecret("pass", "phrase");
        var json = HostCredentialSecret.Serialize(secret);
        StringAssert.Contains(json, "\"password\":\"pass\"");
        StringAssert.Contains(json, "\"passphrase\":\"phrase\"");
        var parsed = HostCredentialSecret.TryParse(json);
        Assert.AreEqual(secret, parsed);
        Assert.IsNull(HostCredentialSecret.TryParse("not json"));
        Assert.IsNull(HostCredentialSecret.TryParse(""));
        Assert.AreEqual("host:host_abc", HostCredentialSecret.VaultName("host_abc"));
    }
}
