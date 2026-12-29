using System.Security.Cryptography;
using System.Text;

namespace Attoy.Import;

/// <summary>WindTerm profile master-password decryption (PBKDF2-HMAC-SHA3-512 + AES-CBC).</summary>
public static class WindTermCrypto
{
    public const int Iterations = 100_000;
    public const int DerivedLength = 48;

    public static byte[] DeriveKeyAndIv(string password, string fingerprint)
    {
        var salt = Encoding.UTF8.GetBytes(fingerprint ?? string.Empty);
        var master = Encoding.UTF8.GetBytes(password ?? string.Empty);
        var result = new byte[DerivedLength];
        var offset = 0;
        for (uint block = 1; offset < DerivedLength; block++)
        {
            var input = new byte[salt.Length + 4];
            Buffer.BlockCopy(salt, 0, input, 0, salt.Length);
            input[^4] = (byte)(block >> 24);
            input[^3] = (byte)(block >> 16);
            input[^2] = (byte)(block >> 8);
            input[^1] = (byte)block;
            var u = HmacSha3_512(master, input);
            var t = (byte[])u.Clone();
            for (var i = 1; i < Iterations; i++)
            {
                u = HmacSha3_512(master, u);
                for (var k = 0; k < t.Length; k++) t[k] ^= u[k];
            }
            var take = Math.Min(t.Length, DerivedLength - offset);
            Buffer.BlockCopy(t, 0, result, offset, take);
            offset += take;
        }
        return result;
    }

    public static bool TryDecryptWithMaterial(string ciphertextBase64, byte[] material, out byte[] plaintext)
    {
        plaintext = [];
        try
        {
            if (material.Length < DerivedLength) return false;
            var cipher = Convert.FromBase64String(ciphertextBase64.Trim());
            if (cipher.Length == 0 || cipher.Length % 16 != 0) return false;
            using var aes = Aes.Create();
            aes.Mode = CipherMode.CBC;
            aes.Padding = PaddingMode.PKCS7;
            aes.Key = material[..32];
            aes.IV = material[32..48];
            using var decryptor = aes.CreateDecryptor();
            plaintext = decryptor.TransformFinalBlock(cipher, 0, cipher.Length);
            return true;
        }
        catch (Exception)
        {
            plaintext = [];
            return false;
        }
    }

    public static bool TryDecrypt(string ciphertextBase64, string password, string fingerprint, out byte[] plaintext)
    {
        var material = DeriveKeyAndIv(password, fingerprint);
        try { return TryDecryptWithMaterial(ciphertextBase64, material, out plaintext); }
        finally { Array.Clear(material); }
    }

    private static byte[] HmacSha3_512(byte[] key, byte[] data)
    {
        const int blockSize = 72;
        if (key.Length > blockSize) key = Sha3_512.Hash(key);
        var ipad = new byte[blockSize];
        var opad = new byte[blockSize];
        for (var i = 0; i < blockSize; i++)
        {
            var k = i < key.Length ? key[i] : (byte)0;
            ipad[i] = (byte)(k ^ 0x36);
            opad[i] = (byte)(k ^ 0x5C);
        }
        var inner = new byte[blockSize + data.Length];
        Buffer.BlockCopy(ipad, 0, inner, 0, blockSize);
        Buffer.BlockCopy(data, 0, inner, blockSize, data.Length);
        var innerHash = Sha3_512.Hash(inner);
        var outer = new byte[blockSize + innerHash.Length];
        Buffer.BlockCopy(opad, 0, outer, 0, blockSize);
        Buffer.BlockCopy(innerHash, 0, outer, blockSize, innerHash.Length);
        return Sha3_512.Hash(outer);
    }
}

/// <summary>UniTerm export protected-field decryption (PBKDF2-HMAC-SHA256 + AES-256-GCM).</summary>
public static class UniTermCrypto
{
    public const int MaxIterations = 10_000_000;
    public const string Prefix = "enc:v1:";

    public static byte[] DeriveKey(string password, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, 32);

    public static bool TryDecryptField(string value, byte[] key, out string plaintext)
    {
        plaintext = value;
        if (string.IsNullOrEmpty(value)) return true;
        if (!value.StartsWith(Prefix, StringComparison.Ordinal)) return true;
        plaintext = string.Empty;
        try
        {
            var body = value[Prefix.Length..];
            var split = body.IndexOf(':');
            if (split <= 0) return false;
            var nonce = Convert.FromBase64String(body[..split]);
            var sealedBytes = Convert.FromBase64String(body[(split + 1)..]);
            var tag = new byte[16];
            var cipher = new byte[sealedBytes.Length - 16];
            Buffer.BlockCopy(sealedBytes, 0, cipher, 0, cipher.Length);
            Buffer.BlockCopy(sealedBytes, cipher.Length, tag, 0, 16);
            var plain = new byte[cipher.Length];
            using var aes = new AesGcm(key, 16);
            aes.Decrypt(nonce, cipher, tag, plain);
            plaintext = Encoding.UTF8.GetString(plain);
            return true;
        }
        catch (Exception)
        {
            plaintext = string.Empty;
            return false;
        }
    }
}

/// <summary>Portable SHA3-512 (Keccak-f[1600]) so Windows/macOS builds do not depend on platform crypto SHA3 support.</summary>
internal static class Sha3_512
{
    private const int Rate = 72;
    private static readonly ulong[] RoundConstants =
    [
        0x0000000000000001UL, 0x0000000000008082UL, 0x800000000000808AUL, 0x8000000080008000UL,
        0x000000000000808BUL, 0x0000000080000001UL, 0x8000000080008081UL, 0x8000000000008009UL,
        0x000000000000008AUL, 0x0000000000000088UL, 0x0000000080008009UL, 0x000000008000000AUL,
        0x000000008000808BUL, 0x800000000000008BUL, 0x8000000000008089UL, 0x8000000000008003UL,
        0x8000000000008002UL, 0x8000000000000080UL, 0x000000000000800AUL, 0x800000008000000AUL,
        0x8000000080008081UL, 0x8000000000008080UL, 0x0000000080000001UL, 0x8000000080008008UL,
    ];

    private static readonly int[] Rotations =
    [
        0, 1, 62, 28, 27, 36, 44, 6, 55, 20, 3, 10, 43, 25, 39, 41, 45, 15, 21, 8, 18, 2, 61, 56, 14,
    ];

    public static byte[] Hash(ReadOnlySpan<byte> data)
    {
        var state = new ulong[25];
        var offset = 0;
        while (offset + Rate <= data.Length)
        {
            AbsorbBlock(state, data.Slice(offset, Rate));
            Permute(state);
            offset += Rate;
        }
        Span<byte> block = stackalloc byte[Rate];
        var remaining = data.Length - offset;
        if (remaining > 0) data.Slice(offset, remaining).CopyTo(block);
        block[remaining] ^= 0x06;
        block[Rate - 1] ^= 0x80;
        AbsorbBlock(state, block);
        Permute(state);
        var output = new byte[64];
        for (var i = 0; i < 64; i++)
            output[i] = (byte)(state[i / 8] >> (8 * (i % 8)));
        return output;
    }

    private static void AbsorbBlock(ulong[] state, ReadOnlySpan<byte> block)
    {
        for (var i = 0; i < Rate / 8; i++)
        {
            ulong lane = 0;
            for (var b = 0; b < 8; b++) lane |= (ulong)block[i * 8 + b] << (8 * b);
            state[i] ^= lane;
        }
    }

    private static void Permute(ulong[] a)
    {
        Span<ulong> c = stackalloc ulong[5];
        Span<ulong> d = stackalloc ulong[5];
        Span<ulong> b = stackalloc ulong[25];
        for (var round = 0; round < 24; round++)
        {
            for (var x = 0; x < 5; x++)
                c[x] = a[x] ^ a[x + 5] ^ a[x + 10] ^ a[x + 15] ^ a[x + 20];
            for (var x = 0; x < 5; x++)
                d[x] = c[(x + 4) % 5] ^ Rotate(c[(x + 1) % 5], 1);
            for (var x = 0; x < 5; x++)
                for (var y = 0; y < 5; y++)
                    a[x + 5 * y] ^= d[x];
            for (var x = 0; x < 5; x++)
                for (var y = 0; y < 5; y++)
                {
                    var index = x + 5 * y;
                    var nx = y;
                    var ny = (2 * x + 3 * y) % 5;
                    b[nx + 5 * ny] = Rotate(a[index], Rotations[index]);
                }
            for (var x = 0; x < 5; x++)
                for (var y = 0; y < 5; y++)
                    a[x + 5 * y] = b[x + 5 * y] ^ (~b[((x + 1) % 5) + 5 * y] & b[((x + 2) % 5) + 5 * y]);
            a[0] ^= RoundConstants[round];
        }
    }

    private static ulong Rotate(ulong value, int offset) => offset == 0 ? value : (value << offset) | (value >> (64 - offset));
}

public interface IUnlockableHostImporter : IHostImporter
{
    bool RequiresPassword(string path);
    HostImportParseResult ParseWithPassword(string path, string masterPassword);
}
