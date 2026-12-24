using System.Text;
using Attoy.Security;

namespace Attoy.Tests.Security;

[TestClass]
public sealed class VaultStoreTests
{
    private string _dir = null!;
    private string _path = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-vault-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _path = Path.Combine(_dir, "vault.json");
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public void Create_set_get_delete_reopen_persists_encrypted()
    {
        var keys = new MemoryKeyStore();
        var vault = VaultStore.OpenOrCreate(_path, keys);
        Assert.IsTrue(vault.IsUnlocked);
        Assert.IsFalse(vault.HasMasterPassword);
        Assert.IsEmpty(vault.ListNames());
        vault.SetSecret("host:h1:credential", "{\"password\":\"secret-password\"}");
        vault.SetSecret("ai:provider", "sk-test-key");
        Assert.IsTrue(vault.HasSecret("host:h1:credential"));
        Assert.AreEqual("sk-test-key", vault.GetSecret("ai:provider"));
        Assert.IsNull(vault.GetSecret("missing"));
        Assert.HasCount(2, vault.ListNames());
        Assert.IsTrue(vault.DeleteSecret("ai:provider"));
        Assert.IsFalse(vault.DeleteSecret("ai:provider"));
        Assert.HasCount(1, vault.ListNames());

        string raw;
        using (var reader = new StreamReader(_path)) raw = reader.ReadToEnd();
        Assert.DoesNotContain("secret-password", raw);
        if (!OperatingSystem.IsWindows())
        {
            var mode = File.GetUnixFileMode(_path);
            Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite, mode);
        }

        // Reopen with the same system key store.
        var reopened = VaultStore.OpenOrCreate(_path, keys);
        Assert.IsTrue(reopened.IsUnlocked);
        Assert.AreEqual("{\"password\":\"secret-password\"}", reopened.GetSecret("host:h1:credential"));
    }

    [TestMethod]
    public void Master_password_unlocks_without_system_key_store()
    {
        var keys = new MemoryKeyStore();
        var vault = VaultStore.OpenOrCreate(_path, keys);
        vault.SetSecret("host:h1", "s3cret");
        vault.SetMasterPassword("master-pass-123", VaultKdfOptions.TestFast);
        Assert.IsTrue(vault.HasMasterPassword);
        vault.Lock();
        Assert.IsFalse(vault.IsUnlocked);
        Assert.ThrowsExactly<VaultLockedException>(() => vault.GetSecret("host:h1"));
        Assert.ThrowsExactly<VaultLockedException>(() => vault.SetSecret("x", "y"));

        // New device: no system key, must unlock with master password.
        var otherKeys = new MemoryKeyStore();
        var locked = VaultStore.OpenOrCreate(_path, otherKeys);
        Assert.IsFalse(locked.IsUnlocked);
        Assert.IsTrue(locked.HasMasterPassword);
        Assert.ThrowsExactly<VaultLockedException>(() => locked.UnlockWithMasterPassword("wrong-password"));
        Assert.IsFalse(locked.IsUnlocked);
        locked.UnlockWithMasterPassword("master-pass-123");
        Assert.IsTrue(locked.IsUnlocked);
        Assert.AreEqual("s3cret", locked.GetSecret("host:h1"));
        locked.SetSecret("new", "value");
        locked.Lock();

        // Changes persist and unlock again with master password.
        var again = VaultStore.OpenOrCreate(_path, new MemoryKeyStore());
        again.UnlockWithMasterPassword("master-pass-123");
        Assert.AreEqual("value", again.GetSecret("new"));
    }

    [TestMethod]
    public void Change_and_remove_master_password_round_trip()
    {
        var keys = new MemoryKeyStore();
        var vault = VaultStore.OpenOrCreate(_path, keys);
        vault.SetSecret("host:h1", "secret-value");
        Assert.ThrowsExactly<VaultException>(() =>
            vault.ChangeMasterPassword("whatever", "new-password-456", VaultKdfOptions.TestFast));

        vault.SetMasterPassword("master-pass-123", VaultKdfOptions.TestFast);
        Assert.IsTrue(vault.HasMasterPassword);
        Assert.ThrowsExactly<VaultLockedException>(() =>
            vault.ChangeMasterPassword("wrong-old-pass", "new-password-456", VaultKdfOptions.TestFast));

        // Old password still works after a failed change.
        vault.Lock();
        vault.UnlockWithMasterPassword("master-pass-123");
        Assert.AreEqual("secret-value", vault.GetSecret("host:h1"));

        vault.ChangeMasterPassword("master-pass-123", "new-password-456", VaultKdfOptions.TestFast);
        vault.Lock();
        Assert.ThrowsExactly<VaultLockedException>(() => vault.UnlockWithMasterPassword("master-pass-123"));
        vault.UnlockWithMasterPassword("new-password-456");
        Assert.AreEqual("secret-value", vault.GetSecret("host:h1"));

        // Simulate a missing system key; removing the master password must store the data key again.
        keys.DeleteKey("vault-key");
        vault.RemoveMasterPassword();
        Assert.IsFalse(vault.HasMasterPassword);
        vault.RemoveMasterPassword(); // idempotent
        var reopened = VaultStore.OpenOrCreate(_path, keys);
        Assert.IsTrue(reopened.IsUnlocked);
        Assert.IsFalse(reopened.HasMasterPassword);
        Assert.AreEqual("secret-value", reopened.GetSecret("host:h1"));
    }

    [TestMethod]
    public void Tampered_vault_or_wrong_system_key_is_rejected()
    {
        var keys = new MemoryKeyStore();
        var vault = VaultStore.OpenOrCreate(_path, keys);
        vault.SetSecret("a", "b");
        vault.SetMasterPassword("master-pass-123", VaultKdfOptions.TestFast);

        var wrongKeys = new MemoryKeyStore();
        wrongKeys.SetKey("vault-key", new byte[32]);
        Assert.ThrowsExactly<VaultException>(() => VaultStore.OpenOrCreate(_path, wrongKeys));

        // Tamper the ciphertext and verify unlock fails.
        var bytes = File.ReadAllBytes(_path);
        var marker = Encoding.UTF8.GetBytes("\"ciphertext\": \"");
        var text = Encoding.UTF8.GetString(bytes);
        var idx = text.IndexOf("\"ciphertext\": \"", StringComparison.Ordinal);
        Assert.IsGreaterThan(0, idx);
        var valueStart = idx + "\"ciphertext\": \"".Length;
        var original = text[valueStart];
        var tampered = text[..valueStart] + (original == 'A' ? 'B' : 'A') + text[(valueStart + 1)..];
        File.WriteAllText(_path, tampered);
        var tamperedStore = VaultStore.OpenOrCreate(_path, new MemoryKeyStore());
        Assert.ThrowsExactly<VaultLockedException>(() => tamperedStore.UnlockWithMasterPassword("master-pass-123"));
    }

    [TestMethod]
    public void File_key_store_round_trips_and_permissions()
    {
        var store = new FileKeyStore(Path.Combine(_dir, "keys"));
        Assert.IsNull(store.GetKey("vault-key"));
        store.SetKey("vault-key", new byte[] { 1, 2, 3, 4 });
        CollectionAssert.AreEqual(new byte[] { 1, 2, 3, 4 }, store.GetKey("vault-key"));
        if (!OperatingSystem.IsWindows())
        {
            var mode = File.GetUnixFileMode(Path.Combine(_dir, "keys", "vault-key.key"));
            Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite, mode);
        }
        store.DeleteKey("vault-key");
        Assert.IsNull(store.GetKey("vault-key"));
        store.DeleteKey("vault-key");
        Assert.ThrowsExactly<ArgumentException>(() => store.GetKey("../escape"));
    }

    [TestMethod]
    public void Vault_works_with_file_key_store_and_rejects_invalid_names()
    {
        var store = new FileKeyStore(Path.Combine(_dir, "keys"));
        var vault = VaultStore.OpenOrCreate(_path, store);
        vault.SetSecret("name", "value");
        var reopened = VaultStore.OpenOrCreate(_path, store);
        Assert.AreEqual("value", reopened.GetSecret("name"));
        Assert.ThrowsExactly<ArgumentException>(() => vault.SetSecret("", "x"));
        Assert.ThrowsExactly<ArgumentException>(() => vault.SetSecret("bad\nname", "x"));
    }

    [TestMethod]
    public void Mac_keychain_store_round_trips_when_available()
    {
        if (!MacKeychainKeyStore.IsAvailable) Assert.Inconclusive("macOS Keychain CLI not available");
        var service = "dev.attoy.test." + Guid.NewGuid().ToString("N");
        var store = new MacKeychainKeyStore(service);
        var name = "vault-key";
        try
        {
            Assert.IsNull(store.GetKey(name));
            store.SetKey(name, new byte[] { 9, 8, 7, 6 });
            CollectionAssert.AreEqual(new byte[] { 9, 8, 7, 6 }, store.GetKey(name));
            store.SetKey(name, new byte[] { 1, 2 });
            CollectionAssert.AreEqual(new byte[] { 1, 2 }, store.GetKey(name));
            store.DeleteKey(name);
            Assert.IsNull(store.GetKey(name));
            store.DeleteKey(name);
        }
        finally
        {
            try { store.DeleteKey(name); } catch (Exception) { }
        }
    }

    [TestMethod]
    public void Mac_sec_item_store_round_trips_when_available()
    {
        if (!MacSecItemKeyStore.IsAvailable) Assert.Inconclusive("macOS Security.framework not available");
        var service = "dev.attoy.test.secitem." + Guid.NewGuid().ToString("N");
        var store = new MacSecItemKeyStore(service);
        var name = "vault-key";
        try
        {
            Assert.IsNull(store.GetKey(name));
            store.SetKey(name, new byte[] { 5, 4, 3, 2, 1 });
            CollectionAssert.AreEqual(new byte[] { 5, 4, 3, 2, 1 }, store.GetKey(name));
            store.SetKey(name, new byte[] { 7, 7 });
            CollectionAssert.AreEqual(new byte[] { 7, 7 }, store.GetKey(name));
            store.DeleteKey(name);
            Assert.IsNull(store.GetKey(name));
            store.DeleteKey(name);
        }
        finally
        {
            try { store.DeleteKey(name); } catch (Exception) { }
        }
    }


    [TestMethod]
    public void Linux_secret_service_store_round_trips_with_helper_script()
    {
        if (OperatingSystem.IsWindows()) Assert.Inconclusive("shell helper test runs on Unix-like hosts");
        var dir = Path.Combine(_dir, "fake-secret");
        Directory.CreateDirectory(dir);
        var helper = Path.Combine(dir, "secret-tool");
        var state = Path.Combine(dir, "state");
        Directory.CreateDirectory(state);
        File.WriteAllText(helper, $"""
            #!/bin/sh
            cmd="$1"; shift
            last=""
            for arg in "$@"; do last="$arg"; done
            file="{state}/$last"
            case "$cmd" in
              lookup) [ -f "$file" ] && cat "$file"; exit 0 ;;
              store) cat > "$file"; exit 0 ;;
              clear) rm -f "$file"; exit 0 ;;
            esac
            exit 1
            """);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(helper, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var store = new LinuxSecretServiceKeyStore("dev.attoy.test", helper);
        try
        {
            Assert.IsNull(store.GetKey("k"));
            store.SetKey("k", new byte[] { 1, 2, 3 });
            CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, store.GetKey("k"));
            store.DeleteKey("k");
            Assert.IsNull(store.GetKey("k"));
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }


    [TestMethod]
    public void Windows_dpapi_store_round_trips_when_available()
    {
        if (!OperatingSystem.IsWindows()) Assert.Inconclusive("Windows DPAPI only available on Windows");
        var dir = Path.Combine(_dir, "dpapi");
        var store = new WindowsDpapiKeyStore(dir);
        Assert.IsNull(store.GetKey("vault-key"));
        store.SetKey("vault-key", new byte[] { 9, 8, 7 });
        CollectionAssert.AreEqual(new byte[] { 9, 8, 7 }, store.GetKey("vault-key"));
        store.DeleteKey("vault-key");
        Assert.IsNull(store.GetKey("vault-key"));
    }

}
