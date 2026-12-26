using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Konscious.Security.Cryptography;

namespace Attoy.Sync;

public sealed record BackupKdfOptions
{
    public int MemoryKiB { get; init; } = 64 * 1024;
    public int Iterations { get; init; } = 3;
    public int Parallelism { get; init; } = 4;
    public int SaltBytes { get; init; } = 16;

    /// <summary>Fast parameters for unit tests only; production exports use the defaults.</summary>
    public static BackupKdfOptions TestFast => new() { MemoryKiB = 1024, Iterations = 1, Parallelism = 1 };
}

public sealed class BackupException : Exception
{
    public BackupException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>
/// Shared encrypted envelope for .attoybak backups and sync payloads.
/// AES-256-GCM with an Argon2id-derived key; the envelope itself contains no secrets.
/// </summary>
public static class EnvelopeCodec
{
    public const int EnvelopeVersion = 1;
    public const int MaxPlaintextBytes = 64 * 1024 * 1024;
    private const int KeyBytes = 32;
    private const int NonceBytes = 12;
    private const int TagBytes = 16;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private sealed class Envelope
    {
        public string Format { get; set; } = string.Empty;
        public int Version { get; set; } = EnvelopeVersion;
        public string CreatedAt { get; set; } = string.Empty;
        public string? AppVersion { get; set; }
        public KdfEnvelope? Kdf { get; set; }
        public CipherEnvelope? Cipher { get; set; }
        public byte[] Ciphertext { get; set; } = [];
    }

    private sealed class KdfEnvelope
    {
        public string Algorithm { get; set; } = "argon2id";
        public byte[] Salt { get; set; } = [];
        public int MemoryKiB { get; set; }
        public int Iterations { get; set; }
        public int Parallelism { get; set; }
    }

    private sealed class CipherEnvelope
    {
        public string Algorithm { get; set; } = "aes-256-gcm";
        public byte[] Nonce { get; set; } = [];
        public byte[] Tag { get; set; } = [];
    }

    public static byte[] Encrypt(byte[] plaintext, string password, string format, BackupKdfOptions? options = null,
        DateTimeOffset? createdAt = null, string? appVersion = null)
    {
        ArgumentNullException.ThrowIfNull(plaintext);
        if (string.IsNullOrEmpty(password)) throw new BackupException("备份密码不能为空");
        if (plaintext.Length > MaxPlaintextBytes) throw new BackupException("备份载荷超过 64 MiB 上限");
        options ??= new BackupKdfOptions();
        ValidateKdf(options);
        var salt = RandomNumberGenerator.GetBytes(options.SaltBytes);
        var nonce = RandomNumberGenerator.GetBytes(NonceBytes);
        var key = DeriveKey(password, salt, options.MemoryKiB, options.Iterations, options.Parallelism);
        try
        {
            var ciphertext = new byte[plaintext.Length];
            var tag = new byte[TagBytes];
            using (var aes = new AesGcm(key, TagBytes))
                aes.Encrypt(nonce, plaintext, ciphertext, tag, Aad(format));
            var envelope = new Envelope
            {
                Format = format,
                Version = EnvelopeVersion,
                CreatedAt = (createdAt ?? DateTimeOffset.UtcNow).ToString("O"),
                AppVersion = appVersion,
                Kdf = new KdfEnvelope
                {
                    Salt = salt,
                    MemoryKiB = options.MemoryKiB,
                    Iterations = options.Iterations,
                    Parallelism = options.Parallelism,
                },
                Cipher = new CipherEnvelope { Nonce = nonce, Tag = tag },
                Ciphertext = ciphertext,
            };
            return JsonSerializer.SerializeToUtf8Bytes(envelope, JsonOptions);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    public static byte[] Decrypt(byte[] envelopeBytes, string password, string expectedFormat)
    {
        ArgumentNullException.ThrowIfNull(envelopeBytes);
        if (string.IsNullOrEmpty(password)) throw new BackupException("备份密码不能为空");
        Envelope? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<Envelope>(envelopeBytes, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new BackupException("备份文件不是有效的加密信封", ex);
        }
        if (envelope is null) throw new BackupException("备份文件为空");
        if (!string.Equals(envelope.Format, expectedFormat, StringComparison.Ordinal))
            throw new BackupException($"不支持的备份格式：{envelope.Format}");
        if (envelope.Version != EnvelopeVersion)
            throw new BackupException($"不支持的备份版本：{envelope.Version}");
        if (envelope.Kdf is null || envelope.Cipher is null)
            throw new BackupException("备份信封缺少加密参数");
        if (!string.Equals(envelope.Kdf.Algorithm, "argon2id", StringComparison.Ordinal) ||
            !string.Equals(envelope.Cipher.Algorithm, "aes-256-gcm", StringComparison.Ordinal))
            throw new BackupException("不支持的备份加密算法");
        if (envelope.Kdf.Salt.Length is < 8 or > 64 ||
            envelope.Kdf.MemoryKiB is < 1024 or > 1024 * 1024 ||
            envelope.Kdf.Iterations is < 1 or > 20 ||
            envelope.Kdf.Parallelism is < 1 or > 64)
            throw new BackupException("备份 KDF 参数超出范围");
        if (envelope.Cipher.Nonce.Length != NonceBytes || envelope.Cipher.Tag.Length != TagBytes ||
            envelope.Ciphertext.Length > MaxPlaintextBytes)
            throw new BackupException("备份密文参数无效");
        var key = DeriveKey(password, envelope.Kdf.Salt, envelope.Kdf.MemoryKiB, envelope.Kdf.Iterations, envelope.Kdf.Parallelism);
        try
        {
            var plaintext = new byte[envelope.Ciphertext.Length];
            using (var aes = new AesGcm(key, TagBytes))
                aes.Decrypt(envelope.Cipher.Nonce, envelope.Ciphertext, envelope.Cipher.Tag, plaintext, Aad(expectedFormat));
            return plaintext;
        }
        catch (CryptographicException ex)
        {
            throw new BackupException("密码错误或备份文件已损坏", ex);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private static void ValidateKdf(BackupKdfOptions options)
    {
        if (options.SaltBytes is < 8 or > 64) throw new BackupException("KDF salt 长度无效");
        if (options.MemoryKiB is < 1024 or > 1024 * 1024) throw new BackupException("KDF 内存参数超出范围");
        if (options.Iterations is < 1 or > 20) throw new BackupException("KDF 迭代次数超出范围");
        if (options.Parallelism is < 1 or > 64) throw new BackupException("KDF 并行度超出范围");
    }

    private static byte[] DeriveKey(string password, byte[] salt, int memoryKiB, int iterations, int parallelism)
    {
        using var argon = new Argon2id(Encoding.UTF8.GetBytes(password))
        {
            Salt = salt,
            MemorySize = memoryKiB,
            Iterations = iterations,
            DegreeOfParallelism = parallelism,
        };
        return argon.GetBytes(KeyBytes);
    }

    private static byte[] Aad(string format) => Encoding.ASCII.GetBytes(format + "-v1");
}
