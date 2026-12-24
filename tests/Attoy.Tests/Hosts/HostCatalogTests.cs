using System.Text;
using Attoy.Core.Hosts;
using Attoy.Core.Records;
using Attoy.Infrastructure.Storage;

namespace Attoy.Tests.Hosts;

[TestClass]
public sealed class HostCatalogTests
{
    private string _dir = null!;
    private ConfigStore _store = null!;
    private HostCatalog _catalog = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-hosts-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _store = ConfigStore.Open(Path.Combine(_dir, "config.db"));
        _catalog = new HostCatalog(_store);
    }

    [TestCleanup]
    public void Cleanup()
    {
        _store.Dispose();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static Host Sample(string label = "prod-web", string address = "10.0.0.8", string user = "deploy", int port = 22) => new()
    {
        Label = label,
        Protocol = HostProtocol.Ssh,
        Address = address,
        Port = port,
        User = user,
        Group = "/prod/web/",
        Tags = ["prod", " web ", "prod"],
        Notes = "primary web node",
        AuthMethod = HostAuthMethod.PrivateKey,
        IdentityFile = "/Users/me/.ssh/id_ed25519",
        Environment = new Dictionary<string, string> { ["LANG"] = "C.UTF-8" },
        LoginCommand = "cd /srv/app",
    };

    [TestMethod]
    public void Host_id_is_stable_from_connection_target()
    {
        var a = HostId.Create(HostProtocol.Ssh, "Example.COM", 22, "deploy");
        var b = HostId.Create(HostProtocol.Ssh, "example.com ", 22, "deploy");
        var c = HostId.Create(HostProtocol.Ssh, "example.com", 2222, "deploy");
        var d = HostId.Create(HostProtocol.Ssh, "example.com", 22, "ops");
        Assert.AreEqual(a, b);
        Assert.AreNotEqual(a, c);
        Assert.AreNotEqual(a, d);
        StringAssert.StartsWith(a, "host_");
        Assert.HasCount(17, a);
    }

    [TestMethod]
    public void Add_normalizes_validates_and_persists()
    {
        var added = _catalog.Add(Sample());
        StringAssert.StartsWith(added.Id, "host_");
        Assert.AreEqual("prod-web", added.Label);
        Assert.AreEqual("prod/web", added.Group);
        CollectionAssert.AreEqual(new[] { "prod", "web" }, added.Tags.ToArray());
        Assert.AreEqual("10.0.0.8", added.Address);
        Assert.AreEqual(HostProtocol.Ssh, added.Protocol);
        Assert.AreEqual(HostAuthMethod.PrivateKey, added.AuthMethod);

        // Stored as a JSON payload under kind "host".
        var record = _store.GetRecord(RecordKinds.Host, added.Id);
        Assert.IsNotNull(record);
        var json = Encoding.UTF8.GetString(record.Payload!);
        StringAssert.Contains(json, "\"protocol\":\"ssh\"");
        StringAssert.Contains(json, "\"authMethod\":\"private_key\"");
        Assert.AreEqual(added.Id, _catalog.Get(added.Id)!.Id);
        Assert.HasCount(1, _catalog.List());
    }

    [TestMethod]
    public void Add_rejects_duplicate_target_and_invalid_hosts()
    {
        var first = _catalog.Add(Sample());
        Assert.ThrowsExactly<HostAlreadyExistsException>(() => _catalog.Add(Sample(label: "another")));

        var errors = HostValidator.Validate(new Host
        {
            Label = "", Address = "has space", Port = 0, User = "bad user", Notes = "line\nbreak",
            Tags = ["a", "a"], Environment = new Dictionary<string, string> { ["1BAD"] = "x" },
            Version = 99,
        });
        Assert.IsGreaterThanOrEqualTo(6, errors.Count, string.Join("; ", errors));
        Assert.ThrowsExactly<HostValidationException>(() => _catalog.Add(new Host { Label = "", Address = "h" }));
        Assert.IsNull(_catalog.Get("missing"));
    }

    [TestMethod]
    public void Update_and_delete_work_with_optimistic_concurrency()
    {
        var host = _catalog.Add(Sample());
        var revision = _catalog.GetRevision(host.Id)!;
        var updated = _catalog.Update(host with { Label = "prod-web-2", Port = 2200, Notes = "updated" }, revision);
        Assert.AreEqual("prod-web-2", updated.Label);
        Assert.AreEqual(2200, updated.Port);
        Assert.AreEqual("updated", _catalog.Get(host.Id)!.Notes);

        // Simulate a concurrent edit made directly in the store after this writer read the host.
        var current = _store.GetRecord(RecordKinds.Host, host.Id)!;
        var concurrent = HostCatalog.Deserialize(current.Payload!) with { Label = "changed-elsewhere" };
        _store.Commit(new Change
        {
            Put = { new RecordEntry { Kind = RecordKinds.Host, Id = host.Id, Payload = HostCatalog.Serialize(concurrent) } },
            Expected = { [new RecordKey(RecordKinds.Host, host.Id)] = current.Payload },
        });
        // Updating with the stale revision must fail rather than overwrite the concurrent label.
        var secondRevision = _catalog.GetRevision(host.Id)!;
        Assert.ThrowsExactly<ConfigConflictException>(() => _catalog.Update(updated with { Notes = "stale" }, revision));
        Assert.AreEqual("changed-elsewhere", _catalog.Get(host.Id)!.Label);
        var latest = _catalog.Update(updated with { Notes = "fresh" }, secondRevision);
        Assert.AreEqual("fresh", _catalog.Get(host.Id)!.Notes);
        Assert.AreEqual(updated.Label, latest.Label);

        _catalog.Delete(host.Id);
        Assert.IsNull(_catalog.Get(host.Id));
        Assert.IsEmpty(_catalog.List());
        Assert.ThrowsExactly<HostNotFoundException>(() => _catalog.Delete(host.Id));
        Assert.ThrowsExactly<HostNotFoundException>(() => _catalog.Update(updated));
    }

    [TestMethod]
    public void List_is_sorted_by_group_then_label()
    {
        _catalog.Add(Sample(label: "b-host", address: "10.0.0.2"));
        _catalog.Add(Sample(label: "a-host", address: "10.0.0.1") with { Group = "dev" });
        _catalog.Add(Sample(label: "a-host", address: "10.0.0.3") with { Group = "prod" });
        var labels = _catalog.List().Select(h => $"{h.Group}/{h.Label}").ToArray();
        CollectionAssert.AreEqual(new[] { "dev/a-host", "prod/a-host", "prod/web/b-host" }, labels);
    }

    [TestMethod]
    public void Protocol_default_ports_match_reference()
    {
        Assert.AreEqual(22, HostDefaults.DefaultPort(HostProtocol.Ssh));
        Assert.AreEqual(23, HostDefaults.DefaultPort(HostProtocol.Telnet));
        Assert.AreEqual(3389, HostDefaults.DefaultPort(HostProtocol.Rdp));
        Assert.AreEqual(5900, HostDefaults.DefaultPort(HostProtocol.Vnc));
        Assert.AreEqual(5930, HostDefaults.DefaultPort(HostProtocol.Spice));
        Assert.AreEqual(2022, HostDefaults.DefaultPort(HostProtocol.Et));
        Assert.AreEqual(21, HostDefaults.DefaultPort(HostProtocol.Ftp));
        Assert.AreEqual(0, HostDefaults.DefaultPort(HostProtocol.Serial));
    }
}
