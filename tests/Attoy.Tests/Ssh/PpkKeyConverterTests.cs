using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Attoy.Protocols.Ssh;
using Konscious.Security.Cryptography;
using Org.BouncyCastle.Crypto.Parameters;

namespace Attoy.Tests.Ssh;

[TestClass]
public sealed class PpkKeyConverterTests
{
    private string _dir = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-ppk-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public async Task Converts_unencrypted_v2_and_encrypted_v3_ed25519_ppk()
    {
        var seed = RandomNumberGenerator.GetBytes(32);
        var pubKey = new Ed25519PrivateKeyParameters(seed, 0).GeneratePublicKey().GetEncoded();
        var publicBlob = SshString("ssh-ed25519").Concat(SshString(pubKey)).ToArray();

        var v2 = BuildPpk(2, "ssh-ed25519", "attoy-v2", publicBlob, SshString(seed), passphrase: null);
        var openSshV2 = PpkKeyConverter.ConvertToOpenSshOrPem(v2, null);
        StringAssert.StartsWith(openSshV2, "-----BEGIN OPENSSH PRIVATE KEY-----");
        await VerifyWithSshKeygenAsync(openSshV2, publicBlob);

        var v3 = BuildPpk(3, "ssh-ed25519", "attoy-v3", publicBlob, SshString(seed), "ppk-pass-123");
        Assert.ThrowsExactly<PpkException>(() => PpkKeyConverter.ConvertToOpenSshOrPem(v3, null));
        Assert.ThrowsExactly<PpkException>(() => PpkKeyConverter.ConvertToOpenSshOrPem(v3, "wrong"));
        var openSshV3 = PpkKeyConverter.ConvertToOpenSshOrPem(v3, "ppk-pass-123");
        await VerifyWithSshKeygenAsync(openSshV3, publicBlob);
    }

    [TestMethod]
    public async Task Converts_rsa_ppk_to_pkcs8_pem()
    {
        using var rsa = RSA.Create(2048);
        var p = rsa.ExportParameters(true);
        using (var sanity = RSA.Create()) { sanity.ImportParameters(p); }
        var publicBlob = SshString("ssh-rsa").Concat(SshMpInt(p.Exponent!)).Concat(SshMpInt(p.Modulus!)).ToArray();
        using var privateBlobStream = new MemoryStream();
        foreach (var part in new[] { p.D!, p.P!, p.Q!, p.InverseQ! })
            privateBlobStream.Write(SshMpInt(part));
        var ppk = BuildPpk(2, "ssh-rsa", "rsa-key", publicBlob, privateBlobStream.ToArray(), passphrase: null);
        var pem = PpkKeyConverter.ConvertToOpenSshOrPem(ppk, null);
        StringAssert.StartsWith(pem, "-----BEGIN PRIVATE KEY-----");
        await VerifyWithSshKeygenAsync(pem, publicBlob);

        // Tampering with the MAC fails closed.
        var tampered = ppk.Replace("Private-MAC: ", "Private-MAC: 00");
        Assert.ThrowsExactly<PpkException>(() => PpkKeyConverter.ConvertToOpenSshOrPem(tampered, null));
    }


    [TestMethod]
    public async Task Converts_ecdsa_ppk_to_pkcs8_pem()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var p = ecdsa.ExportParameters(true);
        var x = Pad(p.Q.X!, 32);
        var y = Pad(p.Q.Y!, 32);
        var point = new byte[65];
        point[0] = 4;
        x.CopyTo(point, 1);
        y.CopyTo(point, 33);
        var publicBlob = SshString("ecdsa-sha2-nistp256").Concat(SshString("nistp256")).Concat(SshString(point)).ToArray();
        var privateBlob = SshMpInt(Pad(p.D!, 32));
        var ppk = BuildPpk(2, "ecdsa-sha2-nistp256", "ec-key", publicBlob, privateBlob, passphrase: null);
        var pem = PpkKeyConverter.ConvertToOpenSshOrPem(ppk, null);
        StringAssert.StartsWith(pem, "-----BEGIN PRIVATE KEY-----");
        await VerifyWithSshKeygenAsync(pem, publicBlob);
        static byte[] Pad(byte[] value, int length)
        {
            if (value.Length == length) return value;
            var result = new byte[length];
            value.CopyTo(result, length - value.Length);
            return result;
        }
    }

    [TestMethod]
    public void Rejects_non_ppk_and_bad_versions()
    {
        Assert.IsFalse(PpkKeyConverter.LooksLikePpk("-----BEGIN OPENSSH PRIVATE KEY-----"));
        Assert.IsTrue(PpkKeyConverter.LooksLikePpk("PuTTY-User-Key-File-3: ssh-ed25519"));
        Assert.ThrowsExactly<PpkException>(() => PpkKeyConverter.ConvertToOpenSshOrPem("not a key", null));
        Assert.ThrowsExactly<PpkException>(() => PpkKeyConverter.ConvertToOpenSshOrPem("PuTTY-User-Key-File-1: ssh-rsa\nEncryption: none", null));
    }

    private async Task VerifyWithSshKeygenAsync(string keyText, byte[] expectedPublicBlob)
    {
        var keygen = FindKeygen();
        if (keygen is null) return;
        var path = Path.Combine(_dir, "key-" + Guid.NewGuid().ToString("N"));
        await File.WriteAllTextAsync(path, keyText);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        var psi = new ProcessStartInfo(keygen)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in new[] { "-y", "-P", string.Empty, "-f", path }) psi.ArgumentList.Add(arg);
        using var process = Process.Start(psi)!;
        var stdout = await process.StandardOutput.ReadToEndAsync();
        var stderr = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.AreEqual(0, process.ExitCode, stderr);
        var line = stdout.Trim().Split('\n')[0].Trim();
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Assert.IsGreaterThanOrEqualTo(2, parts.Length);
        Assert.AreEqual(Convert.ToBase64String(expectedPublicBlob), parts[1]);
    }

    private static string? FindKeygen()
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(dir, OperatingSystem.IsWindows() ? "ssh-keygen.exe" : "ssh-keygen");
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    private static string BuildPpk(int version, string algorithm, string comment, byte[] publicBlob, byte[] privateBlob, string? passphrase)
    {
        var encrypted = passphrase is not null;
        var encryption = encrypted ? "aes256-cbc" : "none";
        byte[] privateForFile = privateBlob;
        byte[] privateForMac = privateBlob;
        byte[] macKey;
        byte[] keyMaterial = [];
        var salt = Enumerable.Repeat((byte)7, 16).ToArray();
        if (encrypted)
        {
            byte[] key, iv;
            if (version >= 3)
            {
                using var argon = new Argon2id(Encoding.UTF8.GetBytes(passphrase!))
                {
                    Salt = salt,
                    MemorySize = 64,
                    Iterations = 1,
                    DegreeOfParallelism = 1,
                };
                keyMaterial = argon.GetBytes(80);
                key = keyMaterial.AsSpan(0, 32).ToArray();
                iv = keyMaterial.AsSpan(32, 16).ToArray();
                macKey = keyMaterial.AsSpan(48, 32).ToArray();
            }
            else
            {
                var material = new List<byte>();
                for (uint counter = 0; material.Count < 32; counter++)
                {
                    var counterBytes = new byte[4];
                    counterBytes[0] = (byte)(counter >> 24);
                    counterBytes[1] = (byte)(counter >> 16);
                    counterBytes[2] = (byte)(counter >> 8);
                    counterBytes[3] = (byte)counter;
                    material.AddRange(SHA1.HashData(counterBytes.Concat(Encoding.UTF8.GetBytes(passphrase!)).ToArray()));
                }
                key = material.Take(32).ToArray();
                iv = new byte[16];
                macKey = SHA1.HashData(Encoding.UTF8.GetBytes("putty-private-key-file-mac-key" + passphrase));
            }
            var padded = new List<byte>(privateBlob);
            while (padded.Count % 16 != 0) padded.Add(0xAB);
            privateForMac = padded.ToArray();
            using var aes = Aes.Create();
            aes.KeySize = 256;
            aes.Mode = CipherMode.CBC;
            aes.Padding = PaddingMode.None;
            aes.Key = key;
            aes.IV = iv;
            using var encryptor = aes.CreateEncryptor();
            privateForFile = encryptor.TransformFinalBlock(privateForMac, 0, privateForMac.Length);
        }
        else if (version >= 3)
        {
            macKey = [];
        }
        else
        {
            macKey = SHA1.HashData(Encoding.UTF8.GetBytes("putty-private-key-file-mac-key" + (passphrase ?? string.Empty)));
        }

        using var macInput = new MemoryStream();
        macInput.Write(SshString(algorithm));
        macInput.Write(SshString(encryption));
        macInput.Write(SshString(comment));
        macInput.Write(SshString(publicBlob));
        macInput.Write(SshString(privateForMac));
        var mac = version >= 3
            ? HMACSHA256.HashData(macKey, macInput.ToArray())
            : HMACSHA1.HashData(macKey, macInput.ToArray());

        var sb = new StringBuilder();
        void Line(string name, string value) => sb.Append(name).Append(": ").Append(value).Append('\n');
        Line($"PuTTY-User-Key-File-{version}", algorithm);
        Line("Encryption", encryption);
        Line("Comment", comment);
        AppendBlob("Public-Lines", publicBlob);
        if (version >= 3 && encrypted)
        {
            Line("Key-Derivation", "Argon2id");
            Line("Argon2-Memory", "64");
            Line("Argon2-Passes", "1");
            Line("Argon2-Parallelism", "1");
            Line("Argon2-Salt", Convert.ToHexString(salt).ToLowerInvariant());
        }
        AppendBlob("Private-Lines", privateForFile);
        Line("Private-MAC", Convert.ToHexString(mac).ToLowerInvariant());
        return sb.ToString();

        void AppendBlob(string name, byte[] blob)
        {
            var b64 = Convert.ToBase64String(blob);
            var count = (b64.Length + 63) / 64;
            Line(name, count.ToString());
            for (var i = 0; i < b64.Length; i += 64)
                sb.Append(b64, i, Math.Min(64, b64.Length - i)).Append('\n');
        }
    }

    private static byte[] SshString(string value) => SshString(Encoding.UTF8.GetBytes(value));
    private static byte[] SshString(byte[] data)
    {
        var result = new byte[4 + data.Length];
        result[0] = (byte)(data.Length >> 24);
        result[1] = (byte)(data.Length >> 16);
        result[2] = (byte)(data.Length >> 8);
        result[3] = (byte)data.Length;
        data.CopyTo(result, 4);
        return result;
    }

    private static byte[] SshMpInt(byte[] unsigned)
    {
        var start = 0;
        while (start < unsigned.Length - 1 && unsigned[start] == 0) start++;
        var trimmed = unsigned.AsSpan(start).ToArray();
        if ((trimmed[0] & 0x80) != 0) trimmed = new byte[] { 0 }.Concat(trimmed).ToArray();
        return SshString(trimmed);
    }
}
