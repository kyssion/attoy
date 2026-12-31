using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Attoy.Core.I18n;
using Konscious.Security.Cryptography;

namespace Attoy.Security;

/// <summary>
/// Application lock (separate from the vault): stores only an Argon2id hash of the
/// lock password in app-lock.json. Locking covers the UI without changing storage.
/// </summary>
public sealed class AppLockService
{
    private sealed class LockFile
    {
        public int Version { get; set; } = 1;
        public required byte[] Salt { get; set; }
        public required byte[] Hash { get; set; }
        public int MemoryKiB { get; set; } = 64 * 1024;
        public int Iterations { get; set; } = 3;
        public int Parallelism { get; set; } = 4;
    }

    private readonly string _path;
    private readonly object _gate = new();
    private LockFile? _config;
    private bool _unlocked;

    private AppLockService(string path, LockFile? config)
    {
        _path = path;
        _config = config;
        _unlocked = config is null;
    }

    public string Path => _path;
    public bool HasPassword => _config is not null;
    public bool IsLocked { get { lock (_gate) return !_unlocked; } }

    public static AppLockService Open(string dataDirectory)
    {
        var path = System.IO.Path.Combine(dataDirectory, "app-lock.json");
        LockFile? config = null;
        if (File.Exists(path))
        {
            try
            {
                config = JsonSerializer.Deserialize<LockFile>(File.ReadAllBytes(path));
                if (config is null || config.Salt.Length < 8 || config.Hash.Length != 32 || config.Version != 1)
                    throw new VaultException("app-lock.json is invalid");
            }
            catch (JsonException ex)
            {
                throw new VaultException("app-lock.json is not valid JSON", ex);
            }
        }
        return new AppLockService(path, config);
    }

    public void SetPassword(string password)
    {
        if (string.IsNullOrEmpty(password) || password.Length < 6)
            throw new ArgumentException(Localization.TCurrent("i18n.security.app_lock_password_min_length"), nameof(password));
        lock (_gate)
        {
            var salt = RandomNumberGenerator.GetBytes(16);
            var config = new LockFile { Salt = salt, Hash = Derive(password, salt, 64 * 1024, 3, 4) };
            Write(config);
            _config = config;
            _unlocked = true;
        }
    }

    public bool Unlock(string password)
    {
        lock (_gate)
        {
            if (_config is null) { _unlocked = true; return true; }
            var derived = Derive(password ?? string.Empty, _config.Salt, _config.MemoryKiB, _config.Iterations, _config.Parallelism);
            if (!CryptographicOperations.FixedTimeEquals(derived, _config.Hash)) return false;
            _unlocked = true;
            return true;
        }
    }

    public bool ChangePassword(string currentPassword, string newPassword)
    {
        lock (_gate)
        {
            if (_config is null) { SetPassword(newPassword); return true; }
            var derived = Derive(currentPassword ?? string.Empty, _config.Salt, _config.MemoryKiB, _config.Iterations, _config.Parallelism);
            if (!CryptographicOperations.FixedTimeEquals(derived, _config.Hash)) return false;
            SetPassword(newPassword);
            return true;
        }
    }

    public void Lock()
    {
        lock (_gate)
        {
            if (_config is not null) _unlocked = false;
        }
    }

    public void ClearPassword()
    {
        lock (_gate)
        {
            _config = null;
            _unlocked = true;
            if (File.Exists(_path)) File.Delete(_path);
        }
    }

    private static byte[] Derive(string password, byte[] salt, int memoryKiB, int iterations, int parallelism)
    {
        using var argon = new Argon2id(Encoding.UTF8.GetBytes(password))
        {
            Salt = salt,
            MemorySize = memoryKiB,
            Iterations = iterations,
            DegreeOfParallelism = parallelism,
        };
        return argon.GetBytes(32);
    }

    private void Write(LockFile config)
    {
        var dir = System.IO.Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(config));
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.Move(temp, _path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) { try { File.Delete(temp); } catch (IOException) { } }
        }
    }
}
