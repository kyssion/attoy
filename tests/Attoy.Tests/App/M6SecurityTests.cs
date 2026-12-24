using System.Diagnostics;
using Attoy.App.Services;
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

    [TestMethod]
    public void Otp_prompt_helper_matches_prompts_and_computes_codes()
    {
        Assert.IsTrue(OtpPromptHelper.IsOtpPrompt("Verification code: "));
        Assert.IsTrue(OtpPromptHelper.IsOtpPrompt("OTP Code"));
        Assert.IsTrue(OtpPromptHelper.IsOtpPrompt("请输入验证码"));
        Assert.IsFalse(OtpPromptHelper.IsOtpPrompt("Password:"));
        Assert.IsTrue(OtpPromptHelper.TryCompute("JBSWY3DPEHPK3PXP", DateTimeOffset.FromUnixTimeSeconds(59), out var code));
        Assert.AreEqual(6, code.Length);
        Assert.IsTrue(OtpPromptHelper.TryCompute("otpauth://totp/x?secret=JBSWY3DPEHPK3PXP&digits=8", DateTimeOffset.FromUnixTimeSeconds(59), out var code8));
        Assert.AreEqual(8, code8.Length);
        Assert.IsFalse(OtpPromptHelper.TryCompute("not-base32!!", DateTimeOffset.UtcNow, out _));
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
    public async Task Keychain_handles_passphrase_protected_key_and_otp_tool()
    {
        if (SshKeyTools.FindSshKeygen() is null) Assert.Inconclusive("ssh-keygen not available");
        using var store = ConfigStore.Open(Path.Combine(_dir, "config2.db"));
        var catalog = new KeychainCatalog(store);
        var vault = VaultStore.OpenOrCreate(Path.Combine(_dir, "vault2.json"), new MemoryKeyStore());
        var vm = new KeychainPageViewModel(catalog, vault);

        var keyDir = Path.Combine(_dir, "enc-key");
        Directory.CreateDirectory(keyDir);
        var keyPath = Path.Combine(keyDir, "id_ed25519");
        var psi = new ProcessStartInfo(SshKeyTools.FindSshKeygen()!)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in new[] { "-q", "-t", "ed25519", "-N", "pass123", "-C", "enc", "-f", keyPath }) psi.ArgumentList.Add(arg);
        using (var proc = Process.Start(psi)!) { await proc.WaitForExitAsync(); Assert.AreEqual(0, proc.ExitCode); }
        var privateText = await File.ReadAllTextAsync(keyPath);
        vm.NewName = "encrypted-key";
        vm.PrivateKeyPassphrase = "pass123";
        vm.PrivateKeyInput = privateText;
        await vm.AddPastedCommand.ExecuteAsync(null);
        Assert.IsFalse(vm.HasError, vm.ErrorMessage);
        Assert.HasCount(1, vm.Entries);
        var secret = vm.GetSecret(vm.Entries[0]);
        Assert.IsNotNull(secret);
        Assert.AreEqual("pass123", secret!.Passphrase);
        StringAssert.Contains(secret.PrivateKey, "OPENSSH PRIVATE KEY");

        vm.OtpInput = "otpauth://totp/Example:alice?secret=JBSWY3DPEHPK3PXP&digits=8";
        vm.GenerateOtpCommand.Execute(null);
        Assert.AreEqual(8, vm.OtpCode.Length);
        StringAssert.Contains(vm.OtpStatus, "8 位");
        vm.OtpInput = "not-valid-base32!!";
        vm.GenerateOtpCommand.Execute(null);
        Assert.AreEqual(string.Empty, vm.OtpCode);
        StringAssert.Contains(vm.OtpStatus, "无效");
    }

    [TestMethod]
    public void Connection_factory_carries_raw_key_data_and_kerberos_flag()
    {
        var host = new Attoy.Core.Hosts.Host
        {
            Label = "krb", Address = "host.example", Port = 22, User = "alice",
            AuthMethod = Attoy.Core.Hosts.HostAuthMethod.KerberosGssapi,
        };
        var options = SshConnectionFactory.Create(
            host,
            new SshConnectionCredentials(null, null, "phrase", false, "-----BEGIN OPENSSH PRIVATE KEY-----", true),
            _dir, null, null, null);
        Assert.IsTrue(options.UseKerberos);
        Assert.AreEqual("-----BEGIN OPENSSH PRIVATE KEY-----", options.PrivateKeyData);
    }

    [TestMethod]
    public async Task Keychain_raw_private_key_connects_to_e2esshd_fixture()
    {
        var port = int.TryParse(Environment.GetEnvironmentVariable("ATTOY_SSH_IT_PORT"), out var p) ? p : 0;
        var identityPath = Environment.GetEnvironmentVariable("ATTOY_SSH_IT_IDENTITY") ?? string.Empty;
        if (port == 0 || identityPath.Length == 0 || !File.Exists(identityPath))
            Assert.Inconclusive("set ATTOY_SSH_IT_PORT and ATTOY_SSH_IT_IDENTITY to run keychain SSH integration");
        var keyText = await File.ReadAllTextAsync(identityPath);
        var options = new Attoy.Protocols.Ssh.SshConnectOptions
        {
            Host = "127.0.0.1", Port = port, User = "spike",
            PrivateKeyData = keyText, PrivateKeyPassphrase = "key-secret",
            KnownHostsPath = Path.Combine(_dir, "known_hosts_kc"),
            HostKeyVerifier = (_, _) => ValueTask.FromResult(Attoy.Protocols.Ssh.SshHostKeyDecision.TrustAndSave),
        };
        await using var session = new Attoy.Protocols.Ssh.TmdsSshSession(options);
        await session.ConnectAsync();
        await using var shell = await session.OpenShellAsync(new Attoy.Protocols.Ssh.SshShellRequest());
        await shell.WriteAsync("echo ATTOY_KEYCHAIN_$((20+2))\n"u8.ToArray());
        var output = new System.Text.StringBuilder();
        var buffer = new byte[2048];
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while (!output.ToString().Contains("ATTOY_KEYCHAIN_22"))
        {
            var read = await shell.ReadAsync(buffer, cts.Token);
            if (read <= 0) break;
            output.Append(System.Text.Encoding.UTF8.GetString(buffer, 0, read));
        }
        StringAssert.Contains(output.ToString(), "ATTOY_KEYCHAIN_22");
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
        vm.RenameSelected("deploy-renamed");
        Assert.AreEqual("deploy-renamed", catalog.Get(id)!.Name);
        vm.SelectedEntry = vm.Entries.First(e => e.Id == id);
        vm.SetCertificateForSelected("ssh-ed25519-cert-v01@openssh.com AAAAC3NzaC1lZDI1NTE5AAAAIcomment");
        Assert.IsNotNull(catalog.Get(id)!.Certificate);
        vm.SelectedEntry = vm.Entries.First(e => e.Id == id);
        Assert.IsTrue(vm.SelectedEntry.HasCertificate);
        vm.ClearCertificateForSelected();
        Assert.IsNull(catalog.Get(id)!.Certificate);
        vm.SelectedEntry = vm.Entries.First(e => e.Id == id);
        vm.SetCertificateForSelected("not-a-cert");
        Assert.IsTrue(vm.HasError);
        vm.SelectedEntry = vm.Entries.First(e => e.Id == id);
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

    [TestMethod]
    public async Task Authorized_keys_deployer_appends_idempotently_over_e2esshd_sftp()
    {
        var port = int.TryParse(Environment.GetEnvironmentVariable("ATTOY_SSH_IT_PORT"), out var p) ? p : 0;
        if (port == 0) Assert.Inconclusive("set ATTOY_SSH_IT_PORT to run SFTP authorized_keys deploy test");
        await using var session = new Attoy.Protocols.Ssh.TmdsSshSession(new Attoy.Protocols.Ssh.SshConnectOptions
        {
            Host = "127.0.0.1", Port = port, User = "spike", Password = "secret",
            KnownHostsPath = Path.Combine(_dir, "known_hosts_ak"),
            HostKeyVerifier = (_, _) => ValueTask.FromResult(Attoy.Protocols.Ssh.SshHostKeyDecision.TrustAndSave),
        });
        await session.ConnectAsync();
        using var sftp = await session.OpenSftpAsync();
        var key = $"ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAI{Guid.NewGuid():N} attoy-test";
        var count1 = await Attoy.App.Services.AuthorizedKeysDeployer.AppendAsync(sftp, key);
        var count2 = await Attoy.App.Services.AuthorizedKeysDeployer.AppendAsync(sftp, key);
        Assert.AreEqual(count1, count2);
        var content = System.Text.Encoding.UTF8.GetString(await sftp.ReadAllBytesAsync(".ssh/authorized_keys"));
        StringAssert.Contains(content, key);
        Assert.AreEqual(1, content.Split(key, StringSplitOptions.None).Length - 1);
    }

    [TestMethod]
    public void Certificate_data_is_carried_through_factory_and_copy()
    {
        var host = new Attoy.Core.Hosts.Host { Label = "cert", Address = "host.example", Port = 22, User = "alice", AuthMethod = Attoy.Core.Hosts.HostAuthMethod.PrivateKey };
        var options = SshConnectionFactory.Create(
            host,
            new SshConnectionCredentials(null, null, null, false, "KEY", false, "ssh-ed25519-cert-v01@openssh.com CERT"),
            _dir, null, null, null);
        Assert.AreEqual("ssh-ed25519-cert-v01@openssh.com CERT", options.CertificateData);
        var copy = options.Copy(null);
        Assert.AreEqual(options.CertificateData, copy.CertificateData);
    }

    [TestMethod]
    public void Dpapi_store_reports_platform_error_off_windows()
    {
        if (OperatingSystem.IsWindows()) Assert.Inconclusive("non-Windows negative test");
        var store = new Attoy.Security.WindowsDpapiKeyStore(Path.Combine(_dir, "dpapi"));
        Assert.ThrowsExactly<Attoy.Security.VaultException>(() => store.SetKey("k", new byte[] { 1 }));
    }

}
