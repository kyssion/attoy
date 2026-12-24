using System.Diagnostics;

namespace Attoy.Security;

/// <summary>Stores key material in the OS credential store or a local file fallback.</summary>
public interface IKeyStore
{
    byte[]? GetKey(string name);
    void SetKey(string name, byte[] key);
    void DeleteKey(string name);
}

public class VaultException : Exception
{
    public VaultException(string message, Exception? inner = null) : base(message, inner) { }
}

public sealed class VaultLockedException : VaultException
{
    public VaultLockedException() : base("vault is locked") { }
}

/// <summary>In-memory key store for tests and ephemeral sessions.</summary>
public sealed class MemoryKeyStore : IKeyStore
{
    private readonly Dictionary<string, byte[]> _keys = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    public byte[]? GetKey(string name)
    {
        lock (_gate) return _keys.TryGetValue(name, out var key) ? key.ToArray() : null;
    }

    public void SetKey(string name, byte[] key)
    {
        lock (_gate) _keys[name] = key.ToArray();
    }

    public void DeleteKey(string name)
    {
        lock (_gate) _keys.Remove(name);
    }
}

/// <summary>Fallback key store: one private file per key (0600 on Unix).</summary>
public sealed class FileKeyStore : IKeyStore
{
    private readonly string _dir;

    public FileKeyStore(string directory)
    {
        _dir = Path.GetFullPath(directory);
        Directory.CreateDirectory(_dir);
    }

    public byte[]? GetKey(string name)
    {
        var file = FileFor(name);
        if (!File.Exists(file)) return null;
        try
        {
            return Convert.FromBase64String(File.ReadAllText(file).Trim());
        }
        catch (FormatException ex)
        {
            throw new VaultException($"invalid key file: {file}", ex);
        }
    }

    public void SetKey(string name, byte[] key)
    {
        var file = FileFor(name);
        Directory.CreateDirectory(_dir);
        var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, Convert.ToBase64String(key));
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.Move(temp, file, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) { try { File.Delete(temp); } catch (IOException) { } }
        }
    }

    public void DeleteKey(string name)
    {
        var file = FileFor(name);
        if (File.Exists(file)) File.Delete(file);
    }

    private string FileFor(string name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > 128 || name.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-')))
            throw new ArgumentException("invalid key name", nameof(name));
        return Path.Combine(_dir, name + ".key");
    }
}

/// <summary>
/// macOS Keychain via the system <c>security</c> CLI (PoC implementation; later replaced
/// by a direct Security.framework SecItem binding).
/// </summary>
public sealed class MacKeychainKeyStore : IKeyStore
{
    private readonly string _service;
    private readonly string _securityPath;

    public MacKeychainKeyStore(string service = "dev.attoy.app", string securityPath = "/usr/bin/security")
    {
        _service = service;
        _securityPath = securityPath;
    }

    public static bool IsAvailable => OperatingSystem.IsMacOS() && File.Exists("/usr/bin/security");

    public byte[]? GetKey(string name)
    {
        var (code, stdout, _) = Run(["find-generic-password", "-s", _service, "-a", name, "-w"]);
        if (code == 44) return null; // errSecItemNotFound
        if (code != 0) throw new VaultException($"keychain read failed (exit {code})");
        try
        {
            return Convert.FromBase64String(stdout.Trim());
        }
        catch (FormatException ex)
        {
            throw new VaultException("keychain returned an invalid key", ex);
        }
    }

    public void SetKey(string name, byte[] key)
    {
        var value = Convert.ToBase64String(key);
        var (code, _, stderr) = Run(["add-generic-password", "-U", "-s", _service, "-a", name, "-w", value]);
        if (code != 0) throw new VaultException($"keychain write failed (exit {code}): {stderr.Trim()}");
    }

    public void DeleteKey(string name)
    {
        var (code, _, _) = Run(["delete-generic-password", "-s", _service, "-a", name]);
        if (code != 0 && code != 44) throw new VaultException($"keychain delete failed (exit {code})");
    }

    private (int Code, string StdOut, string StdErr) Run(string[] args)
    {
        var psi = new ProcessStartInfo(_securityPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        using var process = Process.Start(psi) ?? throw new VaultException("cannot start security CLI");
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        if (!process.WaitForExit(10_000))
        {
            try { process.Kill(true); } catch (Exception) { }
            throw new VaultException("keychain request timed out");
        }
        return (process.ExitCode, stdout, stderr);
    }
}

public static class PlatformKeyStore
{
    /// <summary>
    /// The key store used for the vault data key. Set ATTOY_KEYSTORE=file to force the
    /// file fallback (used by tests and portable profiles); on macOS Keychain is default,
    /// other platforms use the file fallback until DPAPI/libsecret providers land.
    /// </summary>
    public static IKeyStore CreateDefault(string dataDirectory, string keyName = "vault-key")
    {
        if (string.Equals(Environment.GetEnvironmentVariable("ATTOY_KEYSTORE"), "file", StringComparison.OrdinalIgnoreCase))
            return new FileKeyStore(Path.Combine(dataDirectory, "keystore"));
        if (MacKeychainKeyStore.IsAvailable)
            return new MacKeychainKeyStore();
        return new FileKeyStore(Path.Combine(dataDirectory, "keystore"));
    }
}
