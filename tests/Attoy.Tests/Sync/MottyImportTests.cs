using System.Text;
using Attoy.Core.Highlights;
using Attoy.Core.Hosts;
using Attoy.Core.Records;
using Attoy.Core.Snippets;
using Attoy.Infrastructure.Storage;
using Attoy.Sync;

namespace Attoy.Tests.Sync;

[TestClass]
public sealed class MottyImportTests
{
    private string _dir = null!;
    private string _mottyDir = null!;
    private string _targetDir = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-motty-import-" + Guid.NewGuid().ToString("N"));
        _mottyDir = Path.Combine(_dir, "motty");
        _targetDir = Path.Combine(_dir, "attoy");
        Directory.CreateDirectory(_mottyDir);
        Directory.CreateDirectory(_targetDir);
        using var source = ConfigStore.Open(Path.Combine(_mottyDir, "config.db"));
        source.Commit(new Change
        {
            Put =
            {
                new RecordEntry
                {
                    Kind = RecordKinds.Host,
                    Id = "h1",
                    Payload = Encoding.UTF8.GetBytes("""
                        {"o":1,"d":{"id":"h1","label":"motty-host","address":"10.0.0.9","user":"u","port":2222,"group":"prod","tags":["a","b"],"notes":"n","protocol":"ssh","authentication":"key","forward_x11":true,"agent_forward":true,"identities_only":true,"encoding":"UTF-8","login_command":"echo hi"}}
                        """),
                },
                new RecordEntry
                {
                    Kind = RecordKinds.Snippet,
                    Id = "s1",
                    Payload = Encoding.UTF8.GetBytes("""
                        {"o":2,"d":{"name":"motty-snippet","command":"echo hi","group":"g","run":true}}
                        """),
                },
                new RecordEntry
                {
                    Kind = RecordKinds.Highlight,
                    Id = "hl1",
                    Payload = Encoding.UTF8.GetBytes("""
                        {"o":3,"d":{"name":"motty-hl","pattern":"ERROR","regex":false,"color":"red","off":false,"order":5}}
                        """),
                },
                new RecordEntry
                {
                    Kind = RecordKinds.Trigger,
                    Id = "t1",
                    Payload = Encoding.UTF8.GetBytes("""{"o":4,"d":{"name":"ignored"}}"""),
                },
            },
        });
        File.WriteAllText(Path.Combine(_mottyDir, "known_hosts"), "motty.example ssh-ed25519 AAAA\n");
        var schemes = Path.Combine(_mottyDir, "schemes");
        Directory.CreateDirectory(schemes);
        File.WriteAllText(Path.Combine(schemes, "motty.xresources"), "*background: #111111\n");
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public void Preview_and_import_map_hosts_snippets_highlights_and_files()
    {
        var preview = MottyDataImporter.Preview(_mottyDir);
        Assert.AreEqual(1, preview.HostCount);
        Assert.AreEqual(1, preview.SnippetCount);
        Assert.AreEqual(1, preview.HighlightCount);
        Assert.AreEqual(1, preview.UnsupportedRecordCount);
        Assert.IsTrue(preview.HasKnownHosts);
        Assert.AreEqual(1, preview.SchemeCount);
        Assert.IsNotEmpty(preview.Warnings);

        using var target = ConfigStore.Open(Path.Combine(_targetDir, "config.db"));
        var knownHosts = Path.Combine(_targetDir, "known_hosts");
        File.WriteAllText(knownHosts, "existing.example ssh-ed25519 BBBB\n");
        var schemesDir = Path.Combine(_targetDir, "schemes");
        var result = MottyDataImporter.Import(target, _mottyDir, new MottyImportOptions
        {
            KnownHostsPath = knownHosts,
            SchemesDirectory = schemesDir,
        });
        Assert.AreEqual(1, result.ImportedHosts);
        Assert.AreEqual(1, result.ImportedSnippets);
        Assert.AreEqual(1, result.ImportedHighlights);
        Assert.AreEqual(1, result.Skipped);
        Assert.AreEqual(2, result.FilesRestored);

        var host = new HostCatalog(target).List().Single();
        Assert.AreEqual("h1", host.Id);
        Assert.AreEqual("motty-host", host.Label);
        Assert.AreEqual("10.0.0.9", host.Address);
        Assert.AreEqual(2222, host.Port);
        Assert.AreEqual("prod", host.Group);
        Assert.HasCount(2, host.Tags);
        Assert.AreEqual(HostAuthMethod.PrivateKey, host.AuthMethod);
        Assert.IsTrue(host.X11Forwarding);
        Assert.IsTrue(host.AgentForwarding);
        Assert.IsNotNull(host.IdentitiesOnly);
        Assert.IsTrue(host.IdentitiesOnly.Value);
        Assert.AreEqual("echo hi", host.LoginCommand);

        var snippet = new SnippetCatalog(target).List().Single();
        Assert.AreEqual("motty-snippet", snippet.Name);
        Assert.AreEqual("echo hi", snippet.Command);
        Assert.IsTrue(snippet.SendEnter);

        var highlight = new HighlightCatalog(target).List().Single();
        Assert.AreEqual("motty-hl", highlight.Name);
        Assert.AreEqual("ERROR", highlight.Pattern);
        Assert.AreEqual("red", highlight.Color);
        Assert.AreEqual(5, highlight.Priority);

        var known = File.ReadAllText(knownHosts);
        StringAssert.Contains(known, "existing.example");
        StringAssert.Contains(known, "motty.example");
        Assert.IsTrue(File.Exists(Path.Combine(schemesDir, "motty.xresources")));

        // A second import skips already imported records.
        var second = MottyDataImporter.Import(target, _mottyDir, new MottyImportOptions
        {
            KnownHostsPath = knownHosts,
            SchemesDirectory = schemesDir,
        });
        Assert.AreEqual(0, second.ImportedHosts);
        Assert.AreEqual(0, second.ImportedSnippets);
        Assert.AreEqual(0, second.ImportedHighlights);
    }

    [TestMethod]
    public void Missing_directory_or_config_db_is_reported()
    {
        Assert.ThrowsExactly<MottyImportException>(() => MottyDataImporter.Preview(Path.Combine(_dir, "missing")));
        var empty = Path.Combine(_dir, "empty");
        Directory.CreateDirectory(empty);
        Assert.ThrowsExactly<MottyImportException>(() => MottyDataImporter.Preview(empty));
    }
}
