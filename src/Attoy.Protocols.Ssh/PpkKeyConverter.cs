using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Attoy.Core.I18n;
using Konscious.Security.Cryptography;
using Org.BouncyCastle.Crypto.Parameters;

namespace Attoy.Protocols.Ssh;

public sealed class PpkException : Exception
{
    public PpkException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>
/// Parses PuTTY PPK v2/v3 private keys (none/AES-256-CBC, SHA-1/Argon2id KDF) and
/// converts them to a format accepted by Tmds.Ssh: OpenSSH key for Ed25519 and
/// unencrypted PKCS#8 PEM for RSA/ECDSA.
/// </summary>
public static class PpkKeyConverter
{
    private const string Header = "PuTTY-User-Key-File-";
    private const int MaxBlobLines = 10240;
    private const int MaxBlobBytes = 64 << 10;
    private const int MaxArgonMemoryKiB = 512 << 10;
    private const int MaxArgonPasses = 4096;
    private const int MaxArgonLanes = 64;

    private sealed class PpkFile
    {
        public int Version;
        public string Algorithm = string.Empty;
        public string Encryption = string.Empty;
        public string Comment = string.Empty;
        public byte[] Public = [];
        public byte[] Private = [];
        public byte[] Mac = [];
        public string? ArgonFlavor;
        public uint ArgonMemory;
        public uint ArgonPasses;
        public uint ArgonThread;
        public byte[]? ArgonSalt;
    }

    public static bool LooksLikePpk(string? text) =>
        !string.IsNullOrEmpty(text) && text.StartsWith(Header, StringComparison.Ordinal);

    public static string ConvertToOpenSshOrPem(string ppkText, string? passphrase)
    {
        var file = ParseFile(ppkText);
        var encrypted = file.Encryption == "aes256-cbc";
        if (encrypted && string.IsNullOrEmpty(passphrase))
            throw new PpkException(Localization.TCurrent("i18n.protocols.ppk.encrypted_requires_passphrase"));
        if (file.Encryption is not ("none" or "aes256-cbc"))
            throw new PpkException(Localization.FormatCurrent("i18n.protocols.ppk.unsupported_encryption", file.Encryption));
        byte[] privateForMac;
        if (encrypted)
        {
            if (file.Private.Length % 16 != 0) throw new PpkException(Localization.TCurrent("i18n.protocols.ppk.private_block_not_aligned"));
            var material = GetArgonMaterial(file, passphrase ?? string.Empty);
            var key = material.AsSpan(0, 32).ToArray();
            var iv = material.AsSpan(32, 16).ToArray();
            using var aes = Aes.Create();
            aes.KeySize = 256;
            aes.Mode = CipherMode.CBC;
            aes.Padding = PaddingMode.None;
            aes.Key = key;
            aes.IV = iv;
            using var decryptor = aes.CreateDecryptor();
            privateForMac = decryptor.TransformFinalBlock(file.Private, 0, file.Private.Length);
        }
        else
        {
            privateForMac = file.Private;
        }
        VerifyMac(file, passphrase ?? string.Empty, privateForMac);
        return file.Algorithm switch
        {
            "ssh-ed25519" => ConvertEd25519(file, privateForMac),
            "ssh-rsa" => ConvertRsa(file, privateForMac),
            "ecdsa-sha2-nistp256" or "ecdsa-sha2-nistp384" or "ecdsa-sha2-nistp521" => ConvertEcdsa(file, privateForMac),
            _ => throw new PpkException(Localization.FormatCurrent("i18n.protocols.ppk.unsupported_algorithm", file.Algorithm)),
        };
    }

    private static PpkFile ParseFile(string ppkText)
    {
        var lines = ppkText.Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd('\n').Split('\n');
        if (lines.Length == 0) throw new PpkException(Localization.TCurrent("i18n.protocols.ppk.file_empty"));
        if (lines.Length > 4 * MaxBlobLines) throw new PpkException(Localization.TCurrent("i18n.protocols.ppk.too_many_lines"));
        var (firstName, firstValue, firstOk) = ParseHeader(lines[0]);
        if (!firstOk || !firstName.StartsWith(Header, StringComparison.Ordinal))
            throw new PpkException(Localization.TCurrent("i18n.protocols.ppk.not_ppk_file"));
        if (firstName is not (Header + "2" or Header + "3"))
            throw new PpkException(Localization.FormatCurrent("i18n.protocols.ppk.unsupported_version", firstName));
        var file = new PpkFile
        {
            Version = firstName[^1] - '0',
            Algorithm = firstValue,
        };
        var index = 1;
        var sawPublic = false;
        var sawPrivate = false;
        while (index < lines.Length)
        {
            var (name, value, ok) = ParseHeader(lines[index++]);
            if (!ok) throw new PpkException(Localization.TCurrent("i18n.protocols.ppk.invalid_header_line"));
            if (name == "Encryption" && file.Encryption.Length == 0) file.Encryption = value;
            else if (name == "Comment" && file.Comment.Length == 0) file.Comment = value;
            else if (name == "Public-Lines" && !sawPublic)
            {
                file.Public = ReadBlob(lines, ref index, value);
                sawPublic = true;
            }
            else if (name == "Private-Lines" && !sawPrivate)
            {
                file.Private = ReadBlob(lines, ref index, value);
                sawPrivate = true;
            }
            else if (name == "Private-MAC") file.Mac = ParseHex(value);
            else if (name == "Key-Derivation") file.ArgonFlavor = value;
            else if (name == "Argon2-Memory") file.ArgonMemory = ParseUInt32(value, name);
            else if (name == "Argon2-Passes") file.ArgonPasses = ParseUInt32(value, name);
            else if (name == "Argon2-Parallelism") file.ArgonThread = ParseUInt32(value, name);
            else if (name == "Argon2-Salt") file.ArgonSalt = ParseHex(value);
            else throw new PpkException(Localization.FormatCurrent("i18n.protocols.ppk.invalid_or_duplicate_header", name));
        }
        if (!sawPublic || !sawPrivate || file.Mac.Length == 0 || file.Encryption.Length == 0)
            throw new PpkException(Localization.TCurrent("i18n.protocols.ppk.incomplete_file"));
        if (file.Version == 3 && file.Encryption == "aes256-cbc" && (file.ArgonFlavor is null || file.ArgonSalt is null))
            throw new PpkException(Localization.TCurrent("i18n.protocols.ppk.v3_missing_argon2_params"));
        return file;
    }

    private static byte[] GetArgonMaterial(PpkFile file, string passphrase)
    {
        if (file.ArgonFlavor != "Argon2id")
            throw new PpkException(Localization.FormatCurrent("i18n.protocols.ppk.unsupported_kdf",
                file.ArgonFlavor ?? Localization.TCurrent("i18n.protocols.ppk.none")));
        if (file.ArgonMemory == 0 || file.ArgonPasses == 0 || file.ArgonThread == 0 || file.ArgonSalt is null || file.ArgonSalt.Length == 0)
            throw new PpkException(Localization.TCurrent("i18n.protocols.ppk.argon2_params_incomplete"));
        if (file.ArgonMemory > MaxArgonMemoryKiB || file.ArgonPasses > MaxArgonPasses || file.ArgonThread > MaxArgonLanes)
            throw new PpkException(Localization.TCurrent("i18n.protocols.ppk.argon2_params_out_of_range"));
        using var argon = new Argon2id(Encoding.UTF8.GetBytes(passphrase))
        {
            Salt = file.ArgonSalt,
            MemorySize = (int)file.ArgonMemory,
            Iterations = (int)file.ArgonPasses,
            DegreeOfParallelism = (int)file.ArgonThread,
        };
        return argon.GetBytes(80);
    }

    private static void VerifyMac(PpkFile file, string passphrase, byte[] privateForMac)
    {
        byte[] key;
        if (file.Version == 3 && file.Encryption == "aes256-cbc")
            key = GetArgonMaterial(file, passphrase).AsSpan(48, 32).ToArray();
        else if (file.Version == 3)
            key = [];
        else
            key = SHA1.HashData(Encoding.UTF8.GetBytes("putty-private-key-file-mac-key" + passphrase));
        using var ms = new MemoryStream();
        WriteString(ms, Encoding.UTF8.GetBytes(file.Algorithm));
        WriteString(ms, Encoding.UTF8.GetBytes(file.Encryption));
        WriteString(ms, Encoding.UTF8.GetBytes(file.Comment));
        WriteString(ms, file.Public);
        WriteString(ms, privateForMac);
        var input = ms.ToArray();
        byte[] expected;
        if (file.Version == 3)
            expected = HMACSHA256.HashData(key, input);
        else
            expected = HMACSHA1.HashData(key, input);
        if (expected.Length != file.Mac.Length || !CryptographicOperations.FixedTimeEquals(expected, file.Mac))
            throw new PpkException(file.Encryption == "aes256-cbc"
                ? Localization.TCurrent("i18n.protocols.ppk.wrong_passphrase_or_corrupted")
                : Localization.TCurrent("i18n.protocols.ppk.file_corrupted"));
    }

    private static string ConvertEd25519(PpkFile file, byte[] privateBlob)
    {
        var pub = new WireReader(file.Public);
        if (Encoding.ASCII.GetString(pub.TakeString()) != "ssh-ed25519") throw new PpkException(Localization.TCurrent("i18n.protocols.ppk.ed25519_invalid_public_format"));
        var pubKey = pub.TakeString();
        if (pub.Error || pubKey.Length != 32) throw new PpkException(Localization.TCurrent("i18n.protocols.ppk.ed25519_invalid_public_length"));
        var priv = new WireReader(privateBlob);
        var raw = priv.TakeString();
        if (priv.Error || raw.Length is 0 or > 32) throw new PpkException(Localization.TCurrent("i18n.protocols.ppk.ed25519_invalid_private_length"));
        var seed = new byte[32];
        raw.CopyTo(seed, 0);
        var derived = new Ed25519PrivateKeyParameters(seed, 0).GeneratePublicKey().GetEncoded();
        if (!CryptographicOperations.FixedTimeEquals(derived, pubKey))
            throw new PpkException(Localization.TCurrent("i18n.protocols.ppk.ed25519_key_mismatch"));
        return BuildOpenSshEd25519(pubKey, seed, file.Comment);
    }

    private static string BuildOpenSshEd25519(byte[] pubKey, byte[] seed, string comment)
    {
        using var pubBlob = new MemoryStream();
        WriteString(pubBlob, Encoding.ASCII.GetBytes("ssh-ed25519"));
        WriteString(pubBlob, pubKey);
        using var priv = new MemoryStream();
        var check = BitConverter.ToUInt32(RandomNumberGenerator.GetBytes(4));
        WriteUInt32(priv, check);
        WriteUInt32(priv, check);
        WriteString(priv, Encoding.ASCII.GetBytes("ssh-ed25519"));
        WriteString(priv, pubKey);
        var expanded = new byte[64];
        seed.CopyTo(expanded, 0);
        pubKey.CopyTo(expanded, 32);
        WriteString(priv, expanded);
        WriteString(priv, Encoding.UTF8.GetBytes(comment));
        byte pad = 1;
        while (priv.Length % 8 != 0) priv.WriteByte(pad++);
        using var body = new MemoryStream();
        body.Write(Encoding.ASCII.GetBytes("openssh-key-v1\0"));
        WriteString(body, "none"u8.ToArray());
        WriteString(body, "none"u8.ToArray());
        WriteString(body, []);
        WriteUInt32(body, 1);
        WriteString(body, pubBlob.ToArray());
        WriteString(body, priv.ToArray());
        var base64 = Convert.ToBase64String(body.ToArray());
        var sb = new StringBuilder();
        sb.AppendLine("-----BEGIN OPENSSH PRIVATE KEY-----");
        for (var i = 0; i < base64.Length; i += 70)
            sb.AppendLine(base64.Substring(i, Math.Min(70, base64.Length - i)));
        sb.AppendLine("-----END OPENSSH PRIVATE KEY-----");
        return sb.ToString();
    }

    private static string ConvertRsa(PpkFile file, byte[] privateBlob)
    {
        var pub = new WireReader(file.Public);
        if (Encoding.ASCII.GetString(pub.TakeString()) != "ssh-rsa") throw new PpkException(Localization.TCurrent("i18n.protocols.ppk.rsa_invalid_public_format"));
        var exponentRaw = pub.TakeMPInt();
        var modulus = TrimPositive(pub.TakeMPInt());
        if (pub.Error) throw new PpkException(Localization.TCurrent("i18n.protocols.ppk.rsa_incomplete_public"));
        var priv = new WireReader(privateBlob);
        var d = TrimPositive(priv.TakeMPInt());
        var p = TrimPositive(priv.TakeMPInt());
        var q = TrimPositive(priv.TakeMPInt());
        var iqmp = TrimPositive(priv.TakeMPInt());
        if (priv.Error) throw new PpkException(Localization.TCurrent("i18n.protocols.ppk.rsa_incomplete_private"));
        var exponent = TrimPositive(exponentRaw);
        if (exponent.Length > 8) throw new PpkException(Localization.TCurrent("i18n.protocols.ppk.rsa_exponent_out_of_range"));
        try
        {
            using var rsa = RSA.Create();
            rsa.ImportParameters(new RSAParameters
            {
                Modulus = modulus,
                Exponent = exponent,
                D = d,
                P = p,
                Q = q,
                DP = ModUnsigned(d, p),
                DQ = ModUnsigned(d, q),
                InverseQ = iqmp,
            });
            _ = rsa.ExportParameters(true);
            return rsa.ExportPkcs8PrivateKeyPem();
        }
        catch (CryptographicException ex)
        {
            throw new PpkException(Localization.FormatCurrent("i18n.protocols.ppk.rsa_invalid_private_params",
                modulus.Length, exponent.Length, d.Length, p.Length, q.Length, iqmp.Length), ex);
        }
    }

    private static string ConvertEcdsa(PpkFile file, byte[] privateBlob)
    {
        var pub = new WireReader(file.Public);
        if (Encoding.ASCII.GetString(pub.TakeString()) != file.Algorithm) throw new PpkException(Localization.TCurrent("i18n.protocols.ppk.ecdsa_algorithm_mismatch"));
        var curveName = Encoding.ASCII.GetString(pub.TakeString());
        var point = pub.TakeString();
        if (pub.Error || point.Length == 0 || point[0] != 4) throw new PpkException(Localization.TCurrent("i18n.protocols.ppk.ecdsa_invalid_public_point"));
        var curve = curveName switch
        {
            "nistp256" => ECCurve.NamedCurves.nistP256,
            "nistp384" => ECCurve.NamedCurves.nistP384,
            "nistp521" => ECCurve.NamedCurves.nistP521,
            _ => throw new PpkException(Localization.FormatCurrent("i18n.protocols.ppk.unsupported_ecdsa_curve", curveName)),
        };
        var byteLen = curveName switch { "nistp256" => 32, "nistp384" => 48, _ => 66 };
        if (point.Length != 1 + 2 * byteLen) throw new PpkException(Localization.TCurrent("i18n.protocols.ppk.ecdsa_invalid_public_point_length"));
        var priv = new WireReader(privateBlob);
        var d = PadLeft(TrimPositive(priv.TakeMPInt()), byteLen);
        if (priv.Error) throw new PpkException(Localization.TCurrent("i18n.protocols.ppk.ecdsa_incomplete_private"));
        try
        {
            using var ecdsa = ECDsa.Create(new ECParameters
            {
                Curve = curve,
                D = d,
                Q = new ECPoint
                {
                    X = point.AsSpan(1, byteLen).ToArray(),
                    Y = point.AsSpan(1 + byteLen, byteLen).ToArray(),
                },
            });
            _ = ecdsa.ExportParameters(true);
            return ecdsa.ExportPkcs8PrivateKeyPem();
        }
        catch (CryptographicException ex)
        {
            throw new PpkException(Localization.TCurrent("i18n.protocols.ppk.ecdsa_invalid_private_params"), ex);
        }
    }

    private static (string Name, string Value, bool Ok) ParseHeader(string line)
    {
        var index = line.IndexOf(": ", StringComparison.Ordinal);
        return index <= 0 ? (string.Empty, string.Empty, false) : (line[..index], line[(index + 2)..], true);
    }

    private static byte[] ReadBlob(string[] lines, ref int index, string countText)
    {
        if (!int.TryParse(countText, out var count) || count < 0 || count > MaxBlobLines)
            throw new PpkException(Localization.TCurrent("i18n.protocols.ppk.block_invalid_line_count"));
        if (index + count > lines.Length) throw new PpkException(Localization.TCurrent("i18n.protocols.ppk.file_ends_mid_block"));
        var sb = new StringBuilder();
        for (var i = 0; i < count; i++)
        {
            var line = lines[index++];
            if (line.Length > MaxBlobBytes) throw new PpkException(Localization.TCurrent("i18n.protocols.ppk.block_line_too_long"));
            sb.Append(line);
            if (sb.Length > (MaxBlobBytes * 4 / 3) + 8) throw new PpkException(Localization.TCurrent("i18n.protocols.ppk.block_too_large"));
        }
        try
        {
            var blob = Convert.FromBase64String(sb.ToString());
            if (blob.Length > MaxBlobBytes) throw new PpkException(Localization.TCurrent("i18n.protocols.ppk.block_too_large"));
            return blob;
        }
        catch (FormatException ex)
        {
            throw new PpkException(Localization.TCurrent("i18n.protocols.ppk.block_invalid_base64"), ex);
        }
    }

    private static uint ParseUInt32(string value, string name) =>
        uint.TryParse(value, out var parsed) ? parsed : throw new PpkException(Localization.FormatCurrent("i18n.protocols.ppk.invalid_field", name));

    private static byte[] ParseHex(string text)
    {
        if (text.Length % 2 != 0 || text.Length > 2 * MaxBlobBytes) throw new PpkException(Localization.TCurrent("i18n.protocols.ppk.invalid_hex_field"));
        try { return Convert.FromHexString(text); }
        catch (FormatException ex) { throw new PpkException(Localization.TCurrent("i18n.protocols.ppk.invalid_hex_field"), ex); }
    }

    private static byte[] ModUnsigned(byte[] value, byte[] prime)
    {
        var a = new BigInteger(value, isUnsigned: true, isBigEndian: true);
        var m = new BigInteger(prime, isUnsigned: true, isBigEndian: true) - BigInteger.One;
        var result = a % m;
        if (result.Sign < 0) result += m;
        var bytes = result.ToByteArray(isUnsigned: true, isBigEndian: true);
        return bytes.Length == 0 ? [0] : bytes;
    }

    private static byte[] TrimPositive(byte[] value)
    {
        var start = 0;
        while (start < value.Length - 1 && value[start] == 0) start++;
        return value.AsSpan(start).ToArray();
    }

    private static byte[] PadLeft(byte[] value, int length)
    {
        if (value.Length > length) throw new PpkException(Localization.TCurrent("i18n.protocols.ppk.integer_exceeds_curve_length"));
        if (value.Length == length) return value;
        var result = new byte[length];
        value.CopyTo(result, length - value.Length);
        return result;
    }

    private static void WriteUInt32(Stream stream, uint value)
    {
        stream.WriteByte((byte)(value >> 24));
        stream.WriteByte((byte)(value >> 16));
        stream.WriteByte((byte)(value >> 8));
        stream.WriteByte((byte)value);
    }

    private static void WriteString(Stream stream, byte[] data)
    {
        WriteUInt32(stream, (uint)data.Length);
        stream.Write(data, 0, data.Length);
    }

    private sealed class WireReader
    {
        private byte[] _data;
        public bool Error { get; private set; }
        public WireReader(byte[] data) => _data = data;

        public byte[] TakeString()
        {
            if (Error || _data.Length < 4) { Error = true; return []; }
            var length = ((uint)_data[0] << 24) | ((uint)_data[1] << 16) | ((uint)_data[2] << 8) | _data[3];
            if (length > (uint)(_data.Length - 4)) { Error = true; return []; }
            var result = _data.AsSpan(4, (int)length).ToArray();
            _data = _data.AsSpan(4 + (int)length).ToArray();
            return result;
        }

        public byte[] TakeMPInt()
        {
            var raw = TakeString();
            if (!Error && raw.Length > 0 && (raw[0] & 0x80) != 0) Error = true;
            return raw;
        }
    }
}
