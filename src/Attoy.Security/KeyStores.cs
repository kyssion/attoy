using System.Diagnostics;
using System.Runtime.InteropServices;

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

/// <summary>Windows DPAPI-protected key files (per-user encryption via CryptProtectData).</summary>
public sealed class WindowsDpapiKeyStore : IKeyStore
{
    private readonly string _dir;

    public WindowsDpapiKeyStore(string directory)
    {
        _dir = Path.GetFullPath(directory);
        Directory.CreateDirectory(_dir);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(ref DataBlob pDataIn, string? szDataDescr, IntPtr pOptionalEntropy,
        IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, out DataBlob pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(ref DataBlob pDataIn, IntPtr ppszDataDescr, IntPtr pOptionalEntropy,
        IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, out DataBlob pDataOut);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    public byte[]? GetKey(string name)
    {
        var file = FileFor(name);
        if (!File.Exists(file)) return null;
        var encrypted = File.ReadAllBytes(file);
        if (!OperatingSystem.IsWindows()) throw new VaultException("DPAPI key store is only available on Windows");
        var input = ToBlob(encrypted);
        try
        {
            if (!CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, out var output))
                throw new VaultException($"DPAPI decrypt failed ({Marshal.GetLastWin32Error()})");
            try { return FromBlob(output); }
            finally { if (output.pbData != IntPtr.Zero) LocalFree(output.pbData); }
        }
        finally { if (input.pbData != IntPtr.Zero) Marshal.FreeHGlobal(input.pbData); }
    }

    public void SetKey(string name, byte[] key)
    {
        if (!OperatingSystem.IsWindows()) throw new VaultException("DPAPI key store is only available on Windows");
        var input = ToBlob(key);
        try
        {
            if (!CryptProtectData(ref input, "attoy-vault-key", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, out var output))
                throw new VaultException($"DPAPI encrypt failed ({Marshal.GetLastWin32Error()})");
            try { File.WriteAllBytes(FileFor(name), FromBlob(output)); }
            finally { if (output.pbData != IntPtr.Zero) LocalFree(output.pbData); }
        }
        finally { if (input.pbData != IntPtr.Zero) Marshal.FreeHGlobal(input.pbData); }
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
        return Path.Combine(_dir, name + ".dpapi");
    }

    private static DataBlob ToBlob(byte[] bytes)
    {
        var blob = new DataBlob { cbData = bytes.Length, pbData = Marshal.AllocHGlobal(bytes.Length) };
        Marshal.Copy(bytes, 0, blob.pbData, bytes.Length);
        return blob;
    }

    private static byte[] FromBlob(DataBlob blob)
    {
        var bytes = new byte[blob.cbData];
        Marshal.Copy(blob.pbData, bytes, 0, blob.cbData);
        return bytes;
    }
}

/// <summary>Linux Secret Service provider using the freedesktop secret-tool CLI (base64 values).</summary>
public sealed class LinuxSecretServiceKeyStore : IKeyStore
{
    private readonly string _service;
    private readonly string _secretToolPath;

    public LinuxSecretServiceKeyStore(string service = "dev.attoy.app", string secretToolPath = "/usr/bin/secret-tool")
    {
        _service = service;
        _secretToolPath = secretToolPath;
    }

    public static bool IsAvailable => OperatingSystem.IsLinux() && File.Exists("/usr/bin/secret-tool");

    public byte[]? GetKey(string name)
    {
        var (code, stdout, _) = Run(["lookup", "service", _service, "account", name], null);
        if (code != 0) return null;
        var text = stdout.Trim();
        if (text.Length == 0) return null;
        try { return Convert.FromBase64String(text); }
        catch (FormatException ex) { throw new VaultException("secret-tool returned invalid data", ex); }
    }

    public void SetKey(string name, byte[] key)
    {
        var value = Convert.ToBase64String(key);
        var (code, _, stderr) = Run(["store", "--label", "Attoy vault key", "service", _service, "account", name], value);
        if (code != 0) throw new VaultException($"secret-tool store failed ({code}): {stderr.Trim()}");
    }

    public void DeleteKey(string name)
    {
        Run(["clear", "service", _service, "account", name], null);
    }

    private (int Code, string StdOut, string StdErr) Run(string[] args, string? stdin)
    {
        var psi = new ProcessStartInfo(_secretToolPath)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        using var process = Process.Start(psi) ?? throw new VaultException("cannot start secret-tool");
        if (stdin is not null) process.StandardInput.Write(stdin);
        process.StandardInput.Close();
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit(10_000);
        return (process.ExitCode, stdout, stderr);
    }
}


/// <summary>macOS Keychain via Security.framework SecItemAdd/CopyMatching/Delete (no CLI subprocess).</summary>
public sealed class MacSecItemKeyStore : IKeyStore
{
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const string SecurityFramework = "/System/Library/Frameworks/Security.framework/Security";
    private const string LibSystem = "/usr/lib/libSystem.B.dylib";
    private const int ErrSecItemNotFound = -25300;
    private const int ErrSecDuplicateItem = -25299;
    private const uint Utf8 = 0x08000100;

    private readonly string _service;
    private static readonly Lazy<Symbols?> Resolved = new(LoadSymbols);

    private sealed class Symbols
    {
        public IntPtr SecClass;
        public IntPtr SecClassGenericPassword;
        public IntPtr SecAttrService;
        public IntPtr SecAttrAccount;
        public IntPtr SecValueData;
        public IntPtr SecReturnData;
        public IntPtr SecMatchLimit;
        public IntPtr SecMatchLimitOne;
        public IntPtr BooleanTrue;
        public IntPtr KeyCallbacks;
        public IntPtr ValueCallbacks;
    }

    public MacSecItemKeyStore(string service = "dev.attoy.app") => _service = service;

    public static bool IsAvailable => OperatingSystem.IsMacOS();

    [DllImport(LibSystem)] private static extern IntPtr dlopen(string path, int mode);
    [DllImport(LibSystem)] private static extern IntPtr dlsym(IntPtr handle, string symbol);
    [DllImport(CoreFoundation)] private static extern IntPtr CFStringCreateWithCString(IntPtr alloc, string value, uint encoding);
    [DllImport(CoreFoundation)] private static extern IntPtr CFDataCreate(IntPtr alloc, byte[] bytes, nint length);
    [DllImport(CoreFoundation)] private static extern IntPtr CFDictionaryCreate(IntPtr alloc, IntPtr[] keys, IntPtr[] values, nint count, IntPtr keyCallbacks, IntPtr valueCallbacks);
    [DllImport(CoreFoundation)] private static extern void CFRelease(IntPtr value);
    [DllImport(CoreFoundation)] private static extern nint CFDataGetLength(IntPtr data);
    [DllImport(CoreFoundation)] private static extern IntPtr CFDataGetBytePtr(IntPtr data);
    [DllImport(SecurityFramework)] private static extern int SecItemAdd(IntPtr attributes, IntPtr result);
    [DllImport(SecurityFramework)] private static extern int SecItemCopyMatching(IntPtr query, out IntPtr result);
    [DllImport(SecurityFramework)] private static extern int SecItemDelete(IntPtr query);

    private static IntPtr LoadConstant(IntPtr handle, string name, bool pointerVariable)
    {
        var symbol = dlsym(handle, name);
        if (symbol == IntPtr.Zero) return IntPtr.Zero;
        return pointerVariable ? Marshal.ReadIntPtr(symbol) : symbol;
    }

    private static Symbols? LoadSymbols()
    {
        if (!OperatingSystem.IsMacOS()) return null;
        try
        {
            var sec = dlopen(SecurityFramework, 2);
            var cf = dlopen(CoreFoundation, 2);
            if (sec == IntPtr.Zero || cf == IntPtr.Zero) return null;
            var symbols = new Symbols
            {
                SecClass = LoadConstant(sec, "kSecClass", true),
                SecClassGenericPassword = LoadConstant(sec, "kSecClassGenericPassword", true),
                SecAttrService = LoadConstant(sec, "kSecAttrService", true),
                SecAttrAccount = LoadConstant(sec, "kSecAttrAccount", true),
                SecValueData = LoadConstant(sec, "kSecValueData", true),
                SecReturnData = LoadConstant(sec, "kSecReturnData", true),
                SecMatchLimit = LoadConstant(sec, "kSecMatchLimit", true),
                SecMatchLimitOne = LoadConstant(sec, "kSecMatchLimitOne", true),
                BooleanTrue = LoadConstant(cf, "kCFBooleanTrue", true),
                KeyCallbacks = LoadConstant(sec, "kCFTypeDictionaryKeyCallBacks", false),
                ValueCallbacks = LoadConstant(sec, "kCFTypeDictionaryValueCallBacks", false),
            };
            if (symbols.SecClass == IntPtr.Zero || symbols.KeyCallbacks == IntPtr.Zero || symbols.ValueCallbacks == IntPtr.Zero) return null;
            return symbols;
        }
        catch (Exception) { return null; }
    }

    private IntPtr Query(Symbols symbols, string account, bool includeReturn, out List<IntPtr> strings)
    {
        strings = [];
        var keys = new List<IntPtr> { symbols.SecClass, symbols.SecAttrService, symbols.SecAttrAccount };
        var values = new List<IntPtr> { symbols.SecClassGenericPassword, Str(symbols, _service), Str(symbols, account) };
        strings.AddRange(values.Skip(1));
        if (includeReturn)
        {
            keys.Add(symbols.SecReturnData);
            values.Add(symbols.BooleanTrue);
            keys.Add(symbols.SecMatchLimit);
            values.Add(symbols.SecMatchLimitOne);
        }
        return CFDictionaryCreate(IntPtr.Zero, keys.ToArray(), values.ToArray(), keys.Count, symbols.KeyCallbacks, symbols.ValueCallbacks);
    }

    private static IntPtr Str(Symbols symbols, string value) => CFStringCreateWithCString(IntPtr.Zero, value, Utf8);

    private static void Release(IntPtr value)
    {
        if (value != IntPtr.Zero) CFRelease(value);
    }

    public byte[]? GetKey(string name)
    {
        if (!OperatingSystem.IsMacOS()) throw new VaultException("SecItem key store is only available on macOS");
        var symbols = Resolved.Value ?? throw new VaultException("Security.framework symbols unavailable");
        var query = IntPtr.Zero;
        List<IntPtr> strings = [];
        try
        {
            query = Query(symbols, name, includeReturn: true, out strings);
            var status = SecItemCopyMatching(query, out var result);
            if (status == ErrSecItemNotFound) return null;
            if (status != 0) throw new VaultException($"keychain read failed (OSStatus {status})");
            try
            {
                var length = (int)CFDataGetLength(result);
                if (length <= 0) return [];
                var bytes = new byte[length];
                Marshal.Copy(CFDataGetBytePtr(result), bytes, 0, length);
                return bytes;
            }
            finally { Release(result); }
        }
        finally
        {
            foreach (var value in strings) Release(value);
            Release(query);
        }
    }

    public void SetKey(string name, byte[] key)
    {
        if (!OperatingSystem.IsMacOS()) throw new VaultException("SecItem key store is only available on macOS");
        var symbols = Resolved.Value ?? throw new VaultException("Security.framework symbols unavailable");
        DeleteKey(name);
        var keys = new[]
        {
            symbols.SecClass, symbols.SecAttrService, symbols.SecAttrAccount, symbols.SecValueData,
        };
        var service = Str(symbols, _service);
        var account = Str(symbols, name);
        var data = CFDataCreate(IntPtr.Zero, key, key.Length);
        var values = new[] { symbols.SecClassGenericPassword, service, account, data };
        var attributes = IntPtr.Zero;
        try
        {
            attributes = CFDictionaryCreate(IntPtr.Zero, keys, values, keys.Length, symbols.KeyCallbacks, symbols.ValueCallbacks);
            var status = SecItemAdd(attributes, IntPtr.Zero);
            if (status != 0) throw new VaultException($"keychain write failed (OSStatus {status})");
        }
        finally
        {
            Release(service);
            Release(account);
            Release(data);
            Release(attributes);
        }
    }

    public void DeleteKey(string name)
    {
        if (!OperatingSystem.IsMacOS()) throw new VaultException("SecItem key store is only available on macOS");
        var symbols = Resolved.Value ?? throw new VaultException("Security.framework symbols unavailable");
        var query = IntPtr.Zero;
        List<IntPtr> strings = [];
        try
        {
            query = Query(symbols, name, includeReturn: false, out strings);
            var status = SecItemDelete(query);
            if (status != 0 && status != ErrSecItemNotFound && status != ErrSecDuplicateItem)
                throw new VaultException($"keychain delete failed (OSStatus {status})");
        }
        finally
        {
            foreach (var value in strings) Release(value);
            Release(query);
        }
    }
}

public static class PlatformKeyStore
{
    /// <summary>
    /// The key store used for the vault data key. Set ATTOY_KEYSTORE=file to force the
    /// file fallback (used by tests and portable profiles). macOS uses Keychain CLI,
    /// Windows uses DPAPI, Linux uses Secret Service when secret-tool is available.
    /// </summary>
    public static IKeyStore CreateDefault(string dataDirectory, string keyName = "vault-key")
    {
        if (string.Equals(Environment.GetEnvironmentVariable("ATTOY_KEYSTORE"), "file", StringComparison.OrdinalIgnoreCase))
            return new FileKeyStore(Path.Combine(dataDirectory, "keystore"));
        if (MacSecItemKeyStore.IsAvailable)
            return new MacSecItemKeyStore();
        if (MacKeychainKeyStore.IsAvailable)
            return new MacKeychainKeyStore();
        if (OperatingSystem.IsWindows())
            return new WindowsDpapiKeyStore(Path.Combine(dataDirectory, "keystore"));
        if (LinuxSecretServiceKeyStore.IsAvailable)
            return new LinuxSecretServiceKeyStore();
        return new FileKeyStore(Path.Combine(dataDirectory, "keystore"));
    }
}
