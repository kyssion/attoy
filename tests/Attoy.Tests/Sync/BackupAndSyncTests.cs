using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Attoy.Core.Hosts;
using Attoy.Core.Records;
using Attoy.Core.Settings;
using Attoy.Core.Snippets;
using Attoy.Infrastructure.Storage;
using Attoy.Sync;

namespace Attoy.Tests.Sync;

[TestClass]
public sealed class BackupServiceTests
{
    private string _dir = null!;
    private ConfigStore _store = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-sync-backup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _store = ConfigStore.Open(Path.Combine(_dir, "config.db"));
        var hosts = new HostCatalog(_store);
        var host = hosts.Add(new Host { Label = "prod", Address = "10.0.0.8", Port = 22, User = "deploy" });
        hosts.Add(new Host { Label = "gone", Address = "10.0.0.9", Port = 22, User = "deploy" });
        var gone = hosts.List().Single(h => h.Label == "gone");
        hosts.Delete(gone.Id);
        new SnippetCatalog(_store).Add(new Snippet { Name = "uptime", Command = "uptime" });
        new SettingsService(_store).Set("terminal_font_size", 17);
        _ = host;
    }

    [TestCleanup]
    public void Cleanup()
    {
        _store.Dispose();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public void Export_encrypts_payload_and_import_restores_records_and_tombstones()
    {
        var bytes = BackupService.Export(_store, "correct horse", new BackupOptions { Kdf = BackupKdfOptions.TestFast });
        var envelopeText = Encoding.UTF8.GetString(bytes);
        Assert.DoesNotContain("10.0.0.8", envelopeText);
        Assert.DoesNotContain("uptime", envelopeText);
        using var doc = JsonDocument.Parse(bytes);
        Assert.AreEqual("attoybak", doc.RootElement.GetProperty("format").GetString());
        Assert.AreEqual(1, doc.RootElement.GetProperty("version").GetInt32());
        Assert.AreEqual("argon2id", doc.RootElement.GetProperty("kdf").GetProperty("algorithm").GetString());

        var archive = BackupService.Read(bytes, "correct horse");
        Assert.AreEqual(1, archive.Preview.TombstoneCount);
        Assert.IsGreaterThanOrEqualTo(4, archive.Preview.RecordCount);
        Assert.IsTrue(archive.Preview.Kinds.ContainsKey(RecordKinds.Host));

        var targetDir = Path.Combine(_dir, "restore");
        Directory.CreateDirectory(targetDir);
        using var target = ConfigStore.Open(Path.Combine(targetDir, "config.db"));
        var result = BackupService.Import(target, bytes, "correct horse");
        Assert.AreEqual(archive.Preview.RecordCount, result.Applied);
        Assert.IsTrue(File.Exists(Path.Combine(targetDir, "config.db.before-restore")));
        var hosts = new HostCatalog(target).List();
        Assert.HasCount(1, hosts);
        Assert.AreEqual("prod", hosts[0].Label);
        Assert.AreEqual(17, new SettingsService(target).GetInt("terminal_font_size"));
        Assert.AreEqual("uptime", new SnippetCatalog(target).List().Single().Command);
        Assert.IsTrue(target.GetRecord(RecordKinds.Host, hosts[0].Id) is { Deleted: false });
    }

    [TestMethod]
    public void Wrong_password_tampering_and_unknown_version_are_rejected()
    {
        var bytes = BackupService.Export(_store, "secret", new BackupOptions { Kdf = BackupKdfOptions.TestFast });
        Assert.ThrowsExactly<BackupException>(() => BackupService.Read(bytes, "wrong"));
        Assert.ThrowsExactly<BackupException>(() => BackupService.Export(_store, "", new BackupOptions { Kdf = BackupKdfOptions.TestFast }));

        var tampered = bytes.ToArray();
        var index = Array.IndexOf(tampered, (byte)'"', Array.IndexOf(tampered, "ciphertext"u8.ToArray()) + 20);
        tampered[^10] ^= 0x01;
        Assert.ThrowsExactly<BackupException>(() => BackupService.Read(tampered, "secret"));

        var json = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(bytes)!;
        var mutated = JsonSerializer.Deserialize<Dictionary<string, object>>(bytes)!;
        mutated["version"] = 99;
        var versionBytes = JsonSerializer.SerializeToUtf8Bytes(mutated);
        Assert.ThrowsExactly<BackupException>(() => BackupService.Read(versionBytes, "secret"));
        _ = json;
        _ = index;
    }

    [TestMethod]
    public void Optional_local_and_files_round_trip()
    {
        var knownHosts = Path.Combine(_dir, "known_hosts");
        File.WriteAllText(knownHosts, "example.test ssh-ed25519 AAAA\n");
        var schemes = Path.Combine(_dir, "schemes");
        Directory.CreateDirectory(schemes);
        File.WriteAllText(Path.Combine(schemes, "custom.xresources"), "*background: #000000\n");
        _store.Commit(new Change { Local = { ["custom_local"] = Encoding.UTF8.GetBytes("value") } });

        var bytes = BackupService.Export(_store, "pw", new BackupOptions
        {
            IncludeLocal = true,
            KnownHostsPath = knownHosts,
            SchemesDirectory = schemes,
            Kdf = BackupKdfOptions.TestFast,
        });
        var archive = BackupService.Read(bytes, "pw");
        Assert.IsTrue(archive.Preview.HasKnownHosts);
        Assert.AreEqual(1, archive.Preview.SchemeCount);
        Assert.IsTrue(archive.Payload.Local!.ContainsKey("custom_local"));

        var targetDir = Path.Combine(_dir, "restore-files");
        Directory.CreateDirectory(targetDir);
        using var target = ConfigStore.Open(Path.Combine(targetDir, "config.db"));
        var restoreKnown = Path.Combine(targetDir, "known_hosts");
        var restoreSchemes = Path.Combine(targetDir, "schemes");
        var result = BackupService.Import(target, bytes, "pw", new BackupRestoreOptions
        {
            KnownHostsPath = restoreKnown,
            SchemesDirectory = restoreSchemes,
        });
        Assert.AreEqual(2, result.FilesRestored);
        Assert.AreEqual("example.test ssh-ed25519 AAAA\n", File.ReadAllText(restoreKnown));
        Assert.AreEqual("*background: #000000\n", File.ReadAllText(Path.Combine(restoreSchemes, "custom.xresources")));
    }
}

[TestClass]
public sealed class SyncServiceTests
{
    private sealed class MemoryBackend : ISyncBackend
    {
        public string Id => "memory";
        public SyncRemoteState? State { get; set; }
        public int FetchCount { get; private set; }
        public int PushCount { get; private set; }
        public int ConflictsRemaining { get; set; }
        public byte[]? LastPayload { get; private set; }
        public Task<SyncRemoteState?> FetchAsync(CancellationToken cancellationToken = default)
        {
            FetchCount++;
            return Task.FromResult(State is null ? null : new SyncRemoteState(State.ETag, State.Payload?.ToArray()));
        }
        public Task<SyncPushResult> PushAsync(SyncRemoteState? expected, byte[] encryptedPayload, CancellationToken cancellationToken = default)
        {
            PushCount++;
            if (ConflictsRemaining > 0)
            {
                ConflictsRemaining--;
                return Task.FromResult(SyncPushResult.ConflictResult());
            }
            if (!string.Equals(expected?.ETag, State?.ETag, StringComparison.Ordinal))
                return Task.FromResult(SyncPushResult.ConflictResult());
            LastPayload = encryptedPayload.ToArray();
            State = new SyncRemoteState("etag-" + PushCount, encryptedPayload.ToArray());
            return Task.FromResult(SyncPushResult.Ok(State.ETag));
        }
    }

    private string _dir = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-sync-engine-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private ConfigStore OpenStore(string name)
    {
        var dir = Path.Combine(_dir, name);
        Directory.CreateDirectory(dir);
        return ConfigStore.Open(Path.Combine(dir, "config.db"));
    }

    [TestMethod]
    public async Task Two_stores_converge_and_remote_payload_is_encrypted()
    {
        using var a = OpenStore("a");
        using var b = OpenStore("b");
        var hostA = new HostCatalog(a).Add(new Host { Label = "from-a", Address = "10.0.0.1", Port = 22, User = "a" });
        var backend = new MemoryBackend();
        var options = new SyncOptions { Kdf = BackupKdfOptions.TestFast };
        var syncA = new SyncService(a, backend, "sync-password", options);
        var first = await syncA.SyncAsync();
        Assert.IsTrue(first.Success);
        Assert.AreEqual(1, first.Pushed);
        Assert.IsNotNull(backend.LastPayload);
        Assert.DoesNotContain("from-a", Encoding.UTF8.GetString(backend.LastPayload!));

        var syncB = new SyncService(b, backend, "sync-password", options);
        var second = await syncB.SyncAsync();
        Assert.IsTrue(second.Success);
        Assert.IsGreaterThanOrEqualTo(1, second.Applied);
        Assert.AreEqual("from-a", new HostCatalog(b).List().Single().Label);

        new SnippetCatalog(b).Add(new Snippet { Name = "b-snippet", Command = "echo b" });
        var third = await syncB.SyncAsync();
        Assert.IsTrue(third.Success);
        var fourth = await syncA.SyncAsync();
        Assert.IsTrue(fourth.Success);
        Assert.AreEqual("echo b", new SnippetCatalog(a).List().Single().Command);
        _ = hostA;
    }

    [TestMethod]
    public async Task Scope_filters_device_settings_unknown_kinds_and_tombstones_propagate()
    {
        using var a = OpenStore("a");
        using var b = OpenStore("b");
        var settings = new SettingsService(a);
        settings.Set("terminal_scrollback", 21000); // shared setting
        settings.Set("terminal_sixel_advertise", false); // new shared setting
        settings.Set("terminal_force_cursor_style", true); // new shared setting
        settings.Set("theme", "dark"); // device setting
        settings.Set("window_title_follow_session", false); // new device setting
        a.Commit(new Change { Put = { new RecordEntry { Kind = "unknown-kind", Id = "x", Payload = "{}"u8.ToArray() } } });
        var host = new HostCatalog(a).Add(new Host { Label = "h", Address = "10.0.0.2", Port = 22, User = "u" });
        new HostCatalog(a).Delete(host.Id);

        var backend = new MemoryBackend();
        var options = new SyncOptions { Scopes = SyncScope.Settings | SyncScope.Hosts, Kdf = BackupKdfOptions.TestFast };
        var syncA = new SyncService(a, backend, "pw", options);
        Assert.IsTrue((await syncA.SyncAsync()).Success);
        var syncB = new SyncService(b, backend, "pw", options);
        Assert.IsTrue((await syncB.SyncAsync()).Success);

        Assert.AreEqual(21000, new SettingsService(b).GetInt("terminal_scrollback"));
        Assert.IsFalse(new SettingsService(b).GetBool("terminal_sixel_advertise"));
        Assert.IsTrue(new SettingsService(b).GetBool("terminal_force_cursor_style"));
        Assert.AreEqual("system", new SettingsService(b).GetString("theme"));
        Assert.IsTrue(new SettingsService(b).GetBool("window_title_follow_session"));
        Assert.IsNull(b.GetRecord("unknown-kind", "x"));
        Assert.IsTrue(b.GetRecord(RecordKinds.Host, host.Id) is { Deleted: true });
    }

    [TestMethod]
    public async Task Three_devices_converge_with_tombstones_and_hosted_changes()
    {
        using var a = OpenStore("three-a");
        using var b = OpenStore("three-b");
        using var c = OpenStore("three-c");
        var backend = new MemoryBackend();
        var options = new SyncOptions { Kdf = BackupKdfOptions.TestFast };
        var host = new HostCatalog(a).Add(new Host { Label = "shared-host", Address = "10.0.0.20", Port = 22, User = "u" });
        Assert.IsTrue((await new SyncService(a, backend, "pw", options).SyncAsync()).Success);
        Assert.IsTrue((await new SyncService(b, backend, "pw", options).SyncAsync()).Success);
        new SnippetCatalog(b).Add(new Snippet { Name = "from-b", Command = "echo b" });
        Assert.IsTrue((await new SyncService(b, backend, "pw", options).SyncAsync()).Success);
        Assert.IsTrue((await new SyncService(c, backend, "pw", options).SyncAsync()).Success);
        new HostCatalog(c).Add(new Host { Label = "from-c", Address = "10.0.0.21", Port = 22, User = "u" });
        Assert.IsTrue((await new SyncService(c, backend, "pw", options).SyncAsync()).Success);
        Assert.IsTrue((await new SyncService(a, backend, "pw", options).SyncAsync()).Success);
        Assert.IsTrue((await new SyncService(b, backend, "pw", options).SyncAsync()).Success);

        Assert.HasCount(2, new HostCatalog(a).List());
        Assert.HasCount(2, new HostCatalog(b).List());
        Assert.HasCount(2, new HostCatalog(c).List());
        Assert.AreEqual("from-b", new SnippetCatalog(a).List().Single().Name);

        new HostCatalog(a).Delete(host.Id);
        Assert.IsTrue((await new SyncService(a, backend, "pw", options).SyncAsync()).Success);
        Assert.IsTrue((await new SyncService(b, backend, "pw", options).SyncAsync()).Success);
        Assert.IsTrue((await new SyncService(c, backend, "pw", options).SyncAsync()).Success);
        Assert.HasCount(1, new HostCatalog(a).List());
        Assert.HasCount(1, new HostCatalog(b).List());
        Assert.HasCount(1, new HostCatalog(c).List());
    }

    [TestMethod]
    public void Sync_lock_is_exclusive_and_failure_classification_is_stable()
    {
        var dir = Path.Combine(Path.GetTempPath(), "attoy-sync-lock-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var lockPath = Path.Combine(dir, "sync.lock");
        using (var first = SyncLock.TryAcquire(lockPath))
        {
            Assert.ThrowsExactly<SyncBusyException>(() => SyncLock.TryAcquire(lockPath));
        }
        using (var again = SyncLock.TryAcquire(lockPath))
        {
            Assert.IsNotNull(again);
        }
        Assert.AreEqual(SyncFailureKind.Busy, SyncFailureClassifier.Classify(new SyncBusyException("busy")));
        Assert.AreEqual(SyncFailureKind.Auth, SyncFailureClassifier.Classify("S3 认证失败（HTTP 403）"));
        Assert.AreEqual(SyncFailureKind.RateLimit, SyncFailureClassifier.Classify("HTTP 429 限流"));
        Assert.AreEqual(SyncFailureKind.Conflict, SyncFailureClassifier.Classify("409 conflict"));
        Assert.AreEqual(SyncFailureKind.Format, SyncFailureClassifier.Classify("密码错误或备份文件已损坏"));
        Assert.AreEqual(SyncFailureKind.Network, SyncFailureClassifier.Classify(new HttpRequestException("boom")));
        Assert.AreEqual("认证失败（请检查令牌或密码）", SyncFailureClassifier.Describe(SyncFailureKind.Auth));
        try { Directory.Delete(dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public async Task Narrow_scope_preserves_remote_records_outside_scope()
    {
        using var a = OpenStore("scope-a");
        using var b = OpenStore("scope-b");
        new HostCatalog(a).Add(new Host { Label = "host-a", Address = "10.0.0.4", Port = 22, User = "u" });
        new SnippetCatalog(a).Add(new Snippet { Name = "snippet-a", Command = "echo a" });
        var backend = new MemoryBackend();
        var allOptions = new SyncOptions { Kdf = BackupKdfOptions.TestFast };
        Assert.IsTrue((await new SyncService(a, backend, "pw", allOptions).SyncAsync()).Success);

        new HostCatalog(b).Add(new Host { Label = "host-b", Address = "10.0.0.5", Port = 22, User = "u" });
        var hostsOnly = new SyncOptions { Scopes = SyncScope.Hosts, Kdf = BackupKdfOptions.TestFast };
        Assert.IsTrue((await new SyncService(b, backend, "pw", hostsOnly).SyncAsync()).Success);

        // The snippet uploaded by A must still be present in the shared remote blob.
        var plaintext = EnvelopeCodec.Decrypt(backend.State!.Payload!, "pw", SyncService.Format);
        var payload = BackupService.ParsePayload(plaintext);
        Assert.IsTrue(payload.Records.Any(r => r.Kind == RecordKinds.Snippet && r.Id.Length > 0));
        Assert.IsTrue(payload.Records.Any(r => r.Kind == RecordKinds.Host && r.Id.Length > 0));
        // B did not pull the snippet because its scope only enabled Hosts.
        Assert.IsEmpty(new SnippetCatalog(b).List());
    }

    [TestMethod]
    public async Task Conflict_retries_once_and_reports_final_failure()
    {
        using var a = OpenStore("a");
        new HostCatalog(a).Add(new Host { Label = "h", Address = "10.0.0.3", Port = 22, User = "u" });
        var backend = new MemoryBackend { ConflictsRemaining = 1 };
        var sync = new SyncService(a, backend, "pw", new SyncOptions { Kdf = BackupKdfOptions.TestFast });
        var result = await sync.SyncAsync();
        Assert.IsTrue(result.Success);
        Assert.AreEqual(2, backend.FetchCount);
        Assert.AreEqual(2, backend.PushCount);

        backend.ConflictsRemaining = 5;
        var failed = await sync.SyncAsync();
        Assert.IsFalse(failed.Success);
        Assert.IsTrue(failed.Conflict);
    }
}

[TestClass]
public sealed class WebDavSyncBackendTests
{
    private sealed class StubHandler : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];
        public List<string?> AuthorizationHeaders { get; } = [];
        public Queue<HttpResponseMessage> Responses { get; } = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            AuthorizationHeaders.Add(request.Headers.Authorization?.ToString());
            if (Responses.Count == 0) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            return Task.FromResult(Responses.Dequeue());
        }
    }

    [TestMethod]
    public async Task Fetch_and_push_use_etag_conditions_and_auth()
    {
        var handler = new StubHandler();
        using var backend = new WebDavSyncBackend(new WebDavSyncOptions
        {
            BaseUri = new Uri("https://dav.example.test/remote/"),
            RemotePath = "attoy-sync.bin",
            Username = "alice",
            Password = "secret",
        }, handler);
        Assert.AreEqual("https://dav.example.test/remote/attoy-sync.bin", backend.TargetUri.AbsoluteUri);

        handler.Responses.Enqueue(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent("payload"u8.ToArray()),
            Headers = { ETag = new EntityTagHeaderValue("\"v1\"") },
        });
        var state = await backend.FetchAsync();
        Assert.IsNotNull(state);
        Assert.AreEqual("\"v1\"", state.ETag);
        Assert.AreEqual("payload", Encoding.UTF8.GetString(state.Payload!));
        Assert.AreEqual("Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("alice:secret")), handler.AuthorizationHeaders[0]);

        handler.Responses.Enqueue(new HttpResponseMessage(HttpStatusCode.Created)
        {
            Headers = { ETag = new EntityTagHeaderValue("\"v2\"") },
        });
        var pushed = await backend.PushAsync(state, "next"u8.ToArray());
        Assert.IsTrue(pushed.Success);
        Assert.AreEqual("\"v2\"", pushed.ETag);
        Assert.AreEqual("\"v1\"", handler.Requests[1].Headers.IfMatch.ToString());
        Assert.AreEqual(HttpMethod.Put, handler.Requests[1].Method);

        handler.Responses.Enqueue(new HttpResponseMessage(HttpStatusCode.PreconditionFailed));
        var conflict = await backend.PushAsync(state, "next"u8.ToArray());
        Assert.IsTrue(conflict.Conflict);
        Assert.IsFalse(conflict.Success);
    }

    [TestMethod]
    public async Task Fetch_404_returns_null_and_401_throws()
    {
        var handler = new StubHandler();
        using var backend = new WebDavSyncBackend(new WebDavSyncOptions
        {
            BaseUri = new Uri("https://dav.example.test/"),
        }, handler);
        Assert.IsNull(await backend.FetchAsync());
        handler.Responses.Enqueue(new HttpResponseMessage(HttpStatusCode.Unauthorized));
        await Assert.ThrowsExactlyAsync<SyncBackendException>(() => backend.FetchAsync());
    }

    [TestMethod]
    public async Task Redirects_reject_downgrade_and_cross_host_upload_but_strip_auth_on_download()
    {
        var handler = new StubHandler();
        using var backend = new WebDavSyncBackend(new WebDavSyncOptions
        {
            BaseUri = new Uri("https://dav.example.test/"),
            Username = "alice",
            Password = "secret",
        }, handler);

        handler.Responses.Enqueue(new HttpResponseMessage(HttpStatusCode.Found)
        {
            Headers = { Location = new Uri("http://dav.example.test/attoy-sync.bin") },
        });
        await Assert.ThrowsExactlyAsync<SyncBackendException>(() => backend.FetchAsync());

        handler.Responses.Enqueue(new HttpResponseMessage(HttpStatusCode.Found)
        {
            Headers = { Location = new Uri("https://other.example.test/attoy-sync.bin") },
        });
        var upload = await backend.PushAsync(null, "x"u8.ToArray());
        Assert.IsFalse(upload.Success);
        StringAssert.Contains(upload.Error, "跨主机");

        handler.Responses.Enqueue(new HttpResponseMessage(HttpStatusCode.Found)
        {
            Headers = { Location = new Uri("https://other.example.test/attoy-sync.bin") },
        });
        handler.Responses.Enqueue(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent("ok"u8.ToArray()),
        });
        var state = await backend.FetchAsync();
        Assert.IsNotNull(state);
        Assert.AreEqual("ok", Encoding.UTF8.GetString(state.Payload!));
        Assert.IsNotNull(handler.AuthorizationHeaders[^2]);
        Assert.IsNull(handler.AuthorizationHeaders[^1]);
    }

    [TestMethod]
    public void Insecure_http_requires_explicit_opt_in()
    {
        Assert.ThrowsExactly<ArgumentException>(() => new WebDavSyncBackend(new WebDavSyncOptions
        {
            BaseUri = new Uri("http://dav.local/"),
        }));
        using var backend = new WebDavSyncBackend(new WebDavSyncOptions
        {
            BaseUri = new Uri("http://dav.local/"),
            AllowInsecureHttp = true,
        }, new StubHandler());
        Assert.AreEqual("webdav", backend.Id);
    }
}
