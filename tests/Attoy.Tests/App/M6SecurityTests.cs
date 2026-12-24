using Attoy.App.ViewModels;
using Attoy.Core.Security;
using Attoy.Core.Records;
using Attoy.Infrastructure.Storage;
using Attoy.Security;

namespace Attoy.Tests.App;

[TestClass]
public sealed class OtpTests
{
    private const string RfcSecret = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ"; // "12345678901234567890"

    [TestMethod]
    public void Base32_and_rfc4226_hotp_vectors()
    {
        Assert.AreEqual("Hello!", System.Text.Encoding.ASCII.GetString(Base32.Decode("JBSWY3DPEHPK3PXP"), 0, 6));
        var secret = new OtpSecret { Base32Secret = RfcSecret, Digits = 6 };
        string[] expected = ["755224", "287082", "359152", "969429", "338314", "254676", "287922", "162583", "399871", "520489"];
        for (long counter = 0; counter < expected.Length; counter++)
            Assert.AreEqual(expected[counter], OtpGenerator.ComputeHotp(secret, counter), $"counter {counter}");
        Assert.ThrowsExactly<FormatException>(() => Base32.Decode("not-base32!"));
    }

    [TestMethod]
    public void Rfc6238_totp_sha1_sha256_sha512_vectors()
    {
        var at59 = DateTimeOffset.FromUnixTimeSeconds(59);
        Assert.AreEqual("94287082", OtpGenerator.ComputeTotp(new OtpSecret { Base32Secret = RfcSecret, Digits = 8, Algorithm = OtpAlgorithm.Sha1 }, at59));
        var sha256 = new OtpSecret { Base32Secret = Base32Encode("12345678901234567890123456789012"u8.ToArray()), Digits = 8, Algorithm = OtpAlgorithm.Sha256 };
        Assert.AreEqual("46119246", OtpGenerator.ComputeTotp(sha256, at59));
        var sha512 = new OtpSecret { Base32Secret = Base32Encode("1234567890123456789012345678901234567890123456789012345678901234"u8.ToArray()), Digits = 8, Algorithm = OtpAlgorithm.Sha512 };
        Assert.AreEqual("90693936", OtpGenerator.ComputeTotp(sha512, at59));
        Assert.AreEqual(1, OtpGenerator.RemainingSeconds(new OtpSecret { Base32Secret = RfcSecret }, at59));
        Assert.AreEqual(30, OtpGenerator.RemainingSeconds(new OtpSecret { Base32Secret = RfcSecret }, DateTimeOffset.FromUnixTimeSeconds(60)));
    }

    [TestMethod]
    public void Parses_otpauth_uri()
    {
        var secret = OtpGenerator.ParseUri("otpauth://totp/Example:alice@example.com?secret=JBSWY3DPEHPK3PXP&issuer=Example&digits=8&period=60&algorithm=SHA256");
        Assert.AreEqual("JBSWY3DPEHPK3PXP", secret.Base32Secret);
        Assert.AreEqual("Example", secret.Issuer);
        Assert.AreEqual("alice@example.com", secret.Account);
        Assert.AreEqual(8, secret.Digits);
        Assert.AreEqual(60, secret.Period);
        Assert.AreEqual(OtpAlgorithm.Sha256, secret.Algorithm);
        Assert.AreEqual(8, OtpGenerator.ComputeTotp(secret, DateTimeOffset.FromUnixTimeSeconds(0)).Length);
        Assert.ThrowsExactly<FormatException>(() => OtpGenerator.ParseUri("https://example.com"));
        Assert.ThrowsExactly<FormatException>(() => OtpGenerator.ParseUri("otpauth://totp/x?issuer=X"));
    }

    private static string Base32Encode(byte[] bytes)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var sb = new System.Text.StringBuilder();
        int buffer = 0, bits = 0;
        foreach (var b in bytes)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                bits -= 5;
                sb.Append(alphabet[(buffer >> bits) & 31]);
            }
        }
        if (bits > 0) sb.Append(alphabet[(buffer << (5 - bits)) & 31]);
        return sb.ToString();
    }
}

[TestClass]
public sealed class AppLockTests
{
    private string _dir = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-lock-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public void Set_lock_unlock_change_and_reopen()
    {
        var service = AppLockService.Open(_dir);
        Assert.IsFalse(service.HasPassword);
        Assert.IsFalse(service.IsLocked);
        Assert.ThrowsExactly<ArgumentException>(() => service.SetPassword("short"));
        service.SetPassword("secret1");
        Assert.IsTrue(service.HasPassword);
        Assert.IsFalse(service.IsLocked);
        service.Lock();
        Assert.IsTrue(service.IsLocked);
        Assert.IsFalse(service.Unlock("wrong"));
        Assert.IsTrue(service.IsLocked);
        Assert.IsTrue(service.Unlock("secret1"));
        Assert.IsFalse(service.IsLocked);

        // Reopen: a configured lock starts locked.
        var reopened = AppLockService.Open(_dir);
        Assert.IsTrue(reopened.HasPassword);
        Assert.IsTrue(reopened.IsLocked);
        Assert.IsFalse(reopened.Unlock("wrong-password"));
        Assert.IsTrue(reopened.Unlock("secret1"));
        Assert.IsFalse(reopened.ChangePassword("wrong", "newpass1"));
        Assert.IsTrue(reopened.ChangePassword("secret1", "newpass1"));
        reopened.Lock();
        Assert.IsTrue(reopened.Unlock("newpass1"));

        reopened.ClearPassword();
        Assert.IsFalse(reopened.HasPassword);
        Assert.IsFalse(reopened.IsLocked);
        Assert.IsFalse(File.Exists(Path.Combine(_dir, "app-lock.json")));
        Assert.IsFalse(AppLockService.Open(_dir).IsLocked);
    }

    [TestMethod]
    public async Task Keychain_page_generates_stores_and_deletes_when_ssh_keygen_available()
    {
        if (Attoy.App.Services.SshKeyTools.FindSshKeygen() is null)
            Assert.Inconclusive("ssh-keygen not available");
        using var store = ConfigStore.Open(Path.Combine(_dir, "config.db"));
        var catalog = new KeychainCatalog(store);
        var vault = VaultStore.OpenOrCreate(Path.Combine(_dir, "vault.json"), new MemoryKeyStore());
        var vm = new KeychainPageViewModel(catalog, vault);
        vm.NewName = "deploy-key";
        await vm.GenerateCommand.ExecuteAsync(null);
        Assert.IsFalse(vm.HasError, vm.ErrorMessage);
        Assert.HasCount(1, vm.Entries);
        Assert.AreEqual("deploy-key", vm.Entries[0].Name);
        StringAssert.StartsWith(vm.Entries[0].KeyType, "ssh-ed25519");
        StringAssert.StartsWith(vm.Entries[0].PublicKey, "ssh-ed25519 ");
        var privateKey = vm.GetPrivateKey(vm.Entries[0]);
        Assert.IsNotNull(privateKey);
        StringAssert.Contains(privateKey, "OPENSSH PRIVATE KEY");
        Assert.IsTrue(vault.HasSecret(KeychainValidator.VaultName(vm.Entries[0].Id)));

        var id = vm.Entries[0].Id;
        vm.SelectedEntry = vm.Entries[0];
        vm.RequestDeleteCommand.Execute(null);
        Assert.IsTrue(vm.IsDeleteConfirming);
        vm.ConfirmDeleteCommand.Execute(null);
        Assert.IsEmpty(vm.Entries);
        Assert.IsFalse(vault.HasSecret(KeychainValidator.VaultName(id)));

        vault.Lock();
        vm.NewName = "locked";
        await vm.GenerateCommand.ExecuteAsync(null);
        Assert.IsTrue(vm.HasError);
        StringAssert.Contains(vm.ErrorMessage, "保险库");
    }
}
