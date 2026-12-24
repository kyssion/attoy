using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Konscious.Security.Cryptography;

namespace Attoy.Security;

public sealed record VaultKdfOptions
{
    public int MemoryKiB { get; init; } = 64 * 1024;
    public int Iterations { get; init; } = 3;
    public int Parallelism { get; init; } = 4;
    public int SaltBytes { get; init; } = 16;

    /// <summary>Small parameters for unit tests only.</summary>
    public static VaultKdfOptions TestFast => new() { MemoryKiB = 1024, Iterations = 1, Parallelism = 1 };
}

/// <summary>
/// Encrypted secret vault (AES-256-GCM). A random 256-bit data key encrypts the secret
/// map in vault.json; the data key is kept in the OS key store and/or wrapped with an
/// Argon2id key derived from an optional master password. Writes are atomic and 0600.
/// </summary>
public sealed class VaultStore
{
    private const int Version = 1;
    private const int KeyBytes = 32;
    private const int NonceBytes = 12;
    private const int TagBytes = 16;
    private static readonly byte[] SecretsAd = Encoding.ASCII.GetBytes("attoy-vault-secrets-v1");
    private static readonly byte[] DataKeyAd = Encoding.ASCII.GetBytes("attoy-vault-datakey-v1");
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private sealed class VaultEnvelope
    {
        public int Version { get; set; } = VaultStore.Version;
        public KdfEnvelope? Kdf { get; set; }
        public WrapEnvelope? Master { get; set; }
        public required byte[] Nonce { get; set; }
        public required byte[] Ciphertext { get; set; }
        public required byte[] Tag { get; set; }
    }

    private sealed class KdfEnvelope
    {
        public required byte[] Salt { get; set; }
        public int MemoryKiB { get; set; }
        public int Iterations { get; set; }
        public int Parallelism { get; set; }
    }

    private sealed class WrapEnvelope
    {
        public required byte[] Nonce { get; set; }
        public required byte[] Ciphertext { get; set; }
        public required byte[] Tag { get; set; }
    }

    private readonly string _path;
    private readonly IKeyStore _keyStore;
    private readonly string _keyName;
    private readonly object _gate = new();
    private VaultEnvelope _envelope;
    private byte[]? _dataKey;
    private Dictionary<string, string>? _secrets;

    private VaultStore(string path, IKeyStore keyStore, string keyName, VaultEnvelope envelope)
    {
        _path = path;
        _keyStore = keyStore;
        _keyName = keyName;
        _envelope = envelope;
    }

    public string Path => _path;
    public bool IsUnlocked => _dataKey is not null;
    public bool HasMasterPassword => _envelope.Master is not null;

    /// <summary>Opens an existing vault or creates a new empty one.</summary>
    public static VaultStore OpenOrCreate(string path, IKeyStore keyStore, string keyName = "vault-key")
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("path is required", nameof(path));
        ArgumentNullException.ThrowIfNull(keyStore);
        var full = System.IO.Path.GetFullPath(path);
        if (!File.Exists(full))
        {
            var dataKey = RandomNumberGenerator.GetBytes(KeyBytes);
            var emptySecrets = SerializeSecrets(new Dictionary<string, string>());
            var nonce = RandomNumberGenerator.GetBytes(NonceBytes);
            var ciphertext = new byte[emptySecrets.Length];
            var tag = new byte[TagBytes];
            using (var aes = new AesGcm(dataKey, TagBytes))
                aes.Encrypt(nonce, emptySecrets, ciphertext, tag, SecretsAd);
            var envelope = new VaultEnvelope { Nonce = nonce, Ciphertext = ciphertext, Tag = tag };
            var store = new VaultStore(full, keyStore, keyName, envelope);
            store.WriteEnvelope();
            keyStore.SetKey(keyName, dataKey);
            store._dataKey = dataKey;
            store._secrets = new Dictionary<string, string>(StringComparer.Ordinal);
            return store;
        }

        VaultEnvelope loaded;
        try
        {
            loaded = JsonSerializer.Deserialize<VaultEnvelope>(File.ReadAllBytes(full), JsonOptions)
                ?? throw new VaultException("vault file is empty");
        }
        catch (JsonException ex)
        {
            throw new VaultException("vault file is not valid JSON: " + ex.Message, ex);
        }
        if (loaded.Version != Version) throw new VaultException($"unsupported vault version {loaded.Version}");
        ValidateEnvelope(loaded);
        var store2 = new VaultStore(full, keyStore, keyName, loaded);
        var storedKey = keyStore.GetKey(keyName);
        if (storedKey is not null)
        {
            try
            {
                var secrets = DecryptSecrets(storedKey, loaded);
                store2._dataKey = storedKey;
                store2._secrets = secrets;
                return store2;
            }
            catch (Exception ex) when (ex is CryptographicException or VaultException)
            {
                throw new VaultException("stored vault key cannot unlock this vault", ex);
            }
        }
        if (loaded.Master is null)
            throw new VaultException("vault key is missing and no master password is configured");
        return store2; // locked; UnlockWithMasterPassword required
    }

    public void UnlockWithMasterPassword(string masterPassword)
    {
        lock (_gate)
        {
            if (_dataKey is not null && _secrets is not null) return;
            var master = _envelope.Master ?? throw new VaultException("this vault has no master password");
            var kdf = _envelope.Kdf ?? throw new VaultException("vault has no KDF parameters");
            var derived = DeriveKey(masterPassword, kdf);
            try
            {
                var dataKey = new byte[KeyBytes];
                using (var aes = new AesGcm(derived, TagBytes))
                    aes.Decrypt(master.Nonce, master.Ciphertext, master.Tag, dataKey, DataKeyAd);
                var secrets = DecryptSecrets(dataKey, _envelope);
                _dataKey = dataKey;
                _secrets = secrets;
            }
            catch (CryptographicException)
            {
                throw new VaultLockedException();
            }
            finally
            {
                CryptographicOperations.ZeroMemory(derived);
            }
        }
    }

    public void SetMasterPassword(string masterPassword, VaultKdfOptions? options = null)
    {
        if (string.IsNullOrEmpty(masterPassword)) throw new ArgumentException("master password is required", nameof(masterPassword));
        options ??= new VaultKdfOptions();
        ValidateKdfOptions(options);
        lock (_gate)
        {
            RequireDataKey();
            SetMasterPasswordCore(masterPassword, options);
        }
    }

    /// <summary>Verifies the current master password and replaces it with a new one.</summary>
    public void ChangeMasterPassword(string currentPassword, string newPassword, VaultKdfOptions? options = null)
    {
        if (string.IsNullOrEmpty(currentPassword)) throw new ArgumentException("current password is required", nameof(currentPassword));
        if (string.IsNullOrEmpty(newPassword)) throw new ArgumentException("new password is required", nameof(newPassword));
        options ??= new VaultKdfOptions();
        ValidateKdfOptions(options);
        lock (_gate)
        {
            var dataKey = RequireDataKey();
            var master = _envelope.Master ?? throw new VaultException("this vault has no master password");
            var kdf = _envelope.Kdf ?? throw new VaultException("vault has no KDF parameters");
            var derived = DeriveKey(currentPassword, kdf);
            try
            {
                var unwrapped = new byte[KeyBytes];
                using (var aes = new AesGcm(derived, TagBytes))
                    aes.Decrypt(master.Nonce, master.Ciphertext, master.Tag, unwrapped, DataKeyAd);
                if (!CryptographicOperations.FixedTimeEquals(unwrapped, dataKey))
                    throw new VaultLockedException();
            }
            catch (CryptographicException)
            {
                throw new VaultLockedException();
            }
            finally
            {
                CryptographicOperations.ZeroMemory(derived);
            }
            SetMasterPasswordCore(newPassword, options);
        }
    }

    /// <summary>
    /// Removes the master password. The data key is stored in the system key store
    /// first so the vault remains openable on this device without the password.
    /// </summary>
    public void RemoveMasterPassword()
    {
        lock (_gate)
        {
            var dataKey = RequireDataKey();
            if (_envelope.Master is null) return;
            var storedKey = _keyStore.GetKey(_keyName);
            if (storedKey is null || !CryptographicOperations.FixedTimeEquals(storedKey, dataKey))
                _keyStore.SetKey(_keyName, dataKey);
            _envelope.Kdf = null;
            _envelope.Master = null;
            WriteEnvelope();
        }
    }

    private static void ValidateKdfOptions(VaultKdfOptions options)
    {
        if (options.MemoryKiB < 1024 || options.Iterations < 1 || options.Parallelism < 1 || options.SaltBytes < 8)
            throw new ArgumentOutOfRangeException(nameof(options), "KDF parameters are too weak");
    }

    private void SetMasterPasswordCore(string masterPassword, VaultKdfOptions options)
    {
        var dataKey = RequireDataKey();
        var salt = RandomNumberGenerator.GetBytes(options.SaltBytes);
        var kdf = new KdfEnvelope { Salt = salt, MemoryKiB = options.MemoryKiB, Iterations = options.Iterations, Parallelism = options.Parallelism };
        var derived = DeriveKey(masterPassword, kdf);
        try
        {
            var nonce = RandomNumberGenerator.GetBytes(NonceBytes);
            var ciphertext = new byte[KeyBytes];
            var tag = new byte[TagBytes];
            using (var aes = new AesGcm(derived, TagBytes))
                aes.Encrypt(nonce, dataKey, ciphertext, tag, DataKeyAd);
            _envelope.Kdf = kdf;
            _envelope.Master = new WrapEnvelope { Nonce = nonce, Ciphertext = ciphertext, Tag = tag };
            WriteEnvelope();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(derived);
        }
    }

    public void Lock()
    {
        lock (_gate)
        {
            if (_dataKey is not null) CryptographicOperations.ZeroMemory(_dataKey);
            _dataKey = null;
            _secrets = null;
        }
    }

    public bool HasSecret(string name)
    {
        lock (_gate) return RequireSecrets().ContainsKey(name);
    }

    public string? GetSecret(string name)
    {
        lock (_gate) return RequireSecrets().TryGetValue(name, out var value) ? value : null;
    }

    public IReadOnlyList<string> ListNames()
    {
        lock (_gate) return RequireSecrets().Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
    }

    public void SetSecret(string name, string value)
    {
        if (string.IsNullOrEmpty(name) || name.Length > 256 || name.Any(char.IsControl))
            throw new ArgumentException("invalid secret name", nameof(name));
        ArgumentNullException.ThrowIfNull(value);
        lock (_gate)
        {
            var secrets = RequireSecrets();
            secrets[name] = value;
            PersistSecrets();
        }
    }

    public bool DeleteSecret(string name)
    {
        lock (_gate)
        {
            var secrets = RequireSecrets();
            if (!secrets.Remove(name)) return false;
            PersistSecrets();
            return true;
        }
    }

    private void PersistSecrets()
    {
        var dataKey = RequireDataKey();
        var plaintext = SerializeSecrets(_secrets!);
        var nonce = RandomNumberGenerator.GetBytes(NonceBytes);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[TagBytes];
        using (var aes = new AesGcm(dataKey, TagBytes))
            aes.Encrypt(nonce, plaintext, ciphertext, tag, SecretsAd);
        _envelope.Nonce = nonce;
        _envelope.Ciphertext = ciphertext;
        _envelope.Tag = tag;
        WriteEnvelope();
    }

    private void WriteEnvelope()
    {
        var dir = System.IO.Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(_envelope, JsonOptions));
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.Move(temp, _path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) { try { File.Delete(temp); } catch (IOException) { } }
        }
    }

    private byte[] RequireDataKey() => _dataKey ?? throw new VaultLockedException();
    private Dictionary<string, string> RequireSecrets() => _secrets ?? throw new VaultLockedException();

    private static Dictionary<string, string> DecryptSecrets(byte[] dataKey, VaultEnvelope envelope)
    {
        var plaintext = new byte[envelope.Ciphertext.Length];
        using (var aes = new AesGcm(dataKey, TagBytes))
            aes.Decrypt(envelope.Nonce, envelope.Ciphertext, envelope.Tag, plaintext, SecretsAd);
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(plaintext) ?? [];
        }
        catch (JsonException ex)
        {
            throw new VaultException("vault secrets are not valid JSON", ex);
        }
    }

    private static byte[] SerializeSecrets(Dictionary<string, string> secrets) =>
        JsonSerializer.SerializeToUtf8Bytes(secrets);

    private static byte[] DeriveKey(string password, KdfEnvelope kdf)
    {
        if (kdf.MemoryKiB < 1024 || kdf.MemoryKiB > 1024 * 1024 || kdf.Iterations < 1 || kdf.Iterations > 20 ||
            kdf.Parallelism < 1 || kdf.Parallelism > 64 || kdf.Salt.Length < 8)
            throw new VaultException("vault KDF parameters are out of range");
        using var argon = new Argon2id(Encoding.UTF8.GetBytes(password))
        {
            Salt = kdf.Salt,
            MemorySize = kdf.MemoryKiB,
            Iterations = kdf.Iterations,
            DegreeOfParallelism = kdf.Parallelism,
        };
        return argon.GetBytes(KeyBytes);
    }

    private static void ValidateEnvelope(VaultEnvelope envelope)
    {
        if (envelope.Nonce.Length != NonceBytes || envelope.Tag.Length != TagBytes || envelope.Ciphertext.Length > 64 * 1024 * 1024)
            throw new VaultException("vault envelope is invalid");
        if (envelope.Master is { } master)
        {
            if (master.Nonce.Length != NonceBytes || master.Tag.Length != TagBytes || master.Ciphertext.Length != KeyBytes)
                throw new VaultException("vault master wrap is invalid");
            if (envelope.Kdf is null || envelope.Kdf.Salt.Length < 8 || envelope.Kdf.Salt.Length > 64)
                throw new VaultException("vault KDF envelope is invalid");
        }
    }
}
