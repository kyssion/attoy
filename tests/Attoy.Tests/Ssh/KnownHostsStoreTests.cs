using System.Security.Cryptography;
using System.Text;
using Attoy.Protocols.Ssh;

namespace Attoy.Tests.Ssh;

[TestClass]
public sealed class KnownHostsStoreTests
{
    private string _dir = null!;
    private string _path = null!;

    private const string KeyA = "AAAAC3NzaC1lZDI1NTE5AAAAIAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private const string KeyB = "AAAAC3NzaC1lZDI1NTE5AAAAIKqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqo=";

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-kh-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _path = Path.Combine(_dir, "known_hosts");
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public void Host_token_uses_bracket_port_for_nonstandard_ports()
    {
        Assert.AreEqual("example.com", KnownHostsStore.HostToken("Example.COM", 22));
        Assert.AreEqual("[example.com]:2222", KnownHostsStore.HostToken("example.com", 2222));
        Assert.AreEqual("2001:db8::1", KnownHostsStore.HostToken("[2001:db8::1]", 22));
        Assert.AreEqual("[2001:db8::1]:2222", KnownHostsStore.HostToken("2001:db8::1", 2222));
    }

    [TestMethod]
    public void Unknown_trusted_changed_and_revoked_classification()
    {
        var store = new KnownHostsStore(_path);
        Assert.AreEqual(KnownHostStatus.Unknown, store.Lookup("example.com", 22, "ssh-ed25519", KeyA).Status);

        store.Trust("example.com", 22, "ssh-ed25519", KeyA, "test");
        var trusted = store.Lookup("example.com", 22, "ssh-ed25519", KeyA);
        Assert.AreEqual(KnownHostStatus.Trusted, trusted.Status);
        Assert.AreEqual(KnownHostsStore.Fingerprint(KeyA), trusted.Fingerprint);

        var changed = store.Lookup("example.com", 22, "ssh-ed25519", KeyB);
        Assert.AreEqual(KnownHostStatus.Changed, changed.Status);
        Assert.AreEqual("ssh-ed25519", changed.KeyType);
        Assert.AreEqual(KnownHostsStore.Fingerprint(KeyA), changed.Fingerprint);

        // Different port is a different host token.
        Assert.AreEqual(KnownHostStatus.Unknown, store.Lookup("example.com", 2222, "ssh-ed25519", KeyA).Status);

        File.AppendAllText(_path, "@revoked example.com ssh-ed25519 " + KeyB + "\n");
        Assert.AreEqual(KnownHostStatus.Revoked, store.Lookup("example.com", 22, "ssh-ed25519", KeyB).Status);
    }

    [TestMethod]
    public void Trust_replaces_old_key_preserves_comments_other_hosts_and_malformed_lines()
    {
        File.WriteAllLines(_path,
        [
            "# my hosts",
            "other.example ssh-ed25519 " + KeyA,
            "example.com ssh-ed25519 " + KeyB + " old",
            "this is not a known_hosts line",
            "* wildcard-key",
        ]);
        var store = new KnownHostsStore(_path);
        store.Trust("example.com", 22, "ssh-ed25519", KeyA, "new key");
        var text = File.ReadAllText(_path);
        Assert.AreEqual(1, text.Split("example.com ssh-ed25519 " + KeyA).Length - 1);
        StringAssert.Contains(text, "# my hosts");
        StringAssert.Contains(text, "other.example ssh-ed25519 " + KeyA);
        StringAssert.Contains(text, "this is not a known_hosts line");
        StringAssert.Contains(text, "new key");
        // Old key for example.com is gone; other host's same key remains.
        Assert.DoesNotContain("example.com ssh-ed25519 " + KeyB, text);
        var entries = store.List();
        Assert.HasCount(2, entries);
        if (!OperatingSystem.IsWindows())
        {
            var mode = File.GetUnixFileMode(_path);
            Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite, mode);
        }
    }

    [TestMethod]
    public void Remove_deletes_only_exact_host_entries()
    {
        var store = new KnownHostsStore(_path);
        store.Trust("example.com", 22, "ssh-ed25519", KeyA);
        store.Trust("other.com", 22, "ssh-ed25519", KeyB);
        Assert.IsTrue(store.Remove("example.com", 22));
        Assert.IsFalse(store.Remove("example.com", 22));
        Assert.AreEqual(KnownHostStatus.Unknown, store.Lookup("example.com", 22, "ssh-ed25519", KeyA).Status);
        Assert.AreEqual(KnownHostStatus.Trusted, store.Lookup("other.com", 22, "ssh-ed25519", KeyB).Status);
    }

    [TestMethod]
    public void Wildcard_negation_and_hashed_host_patterns_match()
    {
        var token = KnownHostsStore.HostToken("app.example.com", 2222);
        var salt = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 };
        using var hmac = new HMACSHA1(salt);
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(token));
        var hashed = $"|1|{Convert.ToBase64String(salt)}|{Convert.ToBase64String(hash)}";

        File.WriteAllLines(_path,
        [
            "!bad.example.com,*.example.com ssh-ed25519 " + KeyA,
            hashed + " ssh-ed25519 " + KeyB,
        ]);
        var store = new KnownHostsStore(_path);
        // Wildcard matches default port; the non-default port only matches the hashed entry.
        Assert.AreEqual(KnownHostStatus.Trusted, store.Lookup("app.example.com", 22, "ssh-ed25519", KeyA).Status);
        Assert.AreEqual(KnownHostStatus.Unknown, store.Lookup("bad.example.com", 22, "ssh-ed25519", KeyA).Status);
        Assert.AreEqual(KnownHostStatus.Trusted, store.Lookup("app.example.com", 2222, "ssh-ed25519", KeyB).Status);
        Assert.AreEqual(KnownHostStatus.Unknown, store.Lookup("other.test", 2222, "ssh-ed25519", KeyB).Status);
    }

    [TestMethod]
    public void Remove_entry_handles_hashed_wildcard_and_marked_lines_without_touching_others()
    {
        var token = KnownHostsStore.HostToken("hashed.example.com", 2222);
        var salt = new byte[] { 3, 4, 5, 6, 7, 8, 9, 10 };
        using var hmac = new HMACSHA1(salt);
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(token));
        var hashed = $"|1|{Convert.ToBase64String(salt)}|{Convert.ToBase64String(hash)}";
        File.WriteAllLines(_path,
        [
            "# keep me",
            "*.example.com ssh-ed25519 " + KeyA + " wildcard",
            hashed + " ssh-ed25519 " + KeyB + " hashed",
            "@revoked revoked.example.com ssh-ed25519 " + KeyA,
            "other.test ssh-ed25519 " + KeyB,
        ]);
        var store = new KnownHostsStore(_path);
        Assert.HasCount(4, store.List());

        var wildcard = store.List().First(entry => entry.HostPatterns.Contains("*.example.com"));
        Assert.IsTrue(store.RemoveEntry(wildcard));
        Assert.IsFalse(store.RemoveEntry(wildcard)); // stale line number/raw line

        var hashedEntry = store.List().First(entry => entry.Hashed);
        Assert.IsTrue(store.RemoveEntry(hashedEntry));
        var revoked = store.List().First(entry => entry.Marker == "@revoked");
        Assert.IsTrue(store.RemoveEntry(revoked));

        var remaining = store.List();
        Assert.HasCount(1, remaining);
        Assert.AreEqual("other.test", remaining[0].HostPatterns[0]);
        StringAssert.Contains(File.ReadAllText(_path), "# keep me");
        Assert.DoesNotContain("*.example.com", File.ReadAllText(_path));
    }

    [TestMethod]
    public void Fingerprint_is_openssh_sha256_of_key_blob()
    {
        var fp = KnownHostsStore.Fingerprint(KeyA);
        StringAssert.StartsWith(fp, "SHA256:");
        Assert.DoesNotEndWith("=", fp);
        Assert.AreEqual("SHA256:invalid", KnownHostsStore.Fingerprint("not base64"));
    }
}
