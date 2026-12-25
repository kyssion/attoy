using Attoy.App.ViewModels;
using Attoy.Core.Hosts;
using Attoy.Core.Records;
using Attoy.Core.Settings;
using Attoy.Import;
using Attoy.Infrastructure.Storage;

namespace Attoy.Tests.Import;

[TestClass]
public sealed class HostImporterTests
{
    private string _dir = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-import-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private string Write(string name, string content)
    {
        var path = Path.Combine(_dir, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    [TestMethod]
    public void Openssh_config_parses_blocks_and_skips_wildcards_and_git_blocks()
    {
        var path = Write("config", """
            Host web-prod
              HostName 10.0.0.10
              User deploy
              Port 2222
              IdentityFile ~/.ssh/id_web
              ServerAliveInterval 45
              ServerAliveCountMax 5
              IdentitiesOnly yes
              ProxyCommand nc %h %p
              SetEnv FOO=bar,BAZ="a b"
              ForwardAgent yes
            Host *
              ServerAliveInterval 30
            Host github.com
              User git
            Host db db-alias
              HostName db.internal
            """);
        var result = new OpenSshConfigParser().Parse(path);
        Assert.HasCount(2, result.Entries);
        var web = result.Entries.First(e => e.Host.Label == "web-prod").Host;
        Assert.AreEqual("10.0.0.10", web.Address);
        Assert.AreEqual(2222, web.Port);
        Assert.AreEqual("deploy", web.User);
        Assert.AreEqual("nc %h %p", web.ProxyCommand);
        Assert.AreEqual(45, web.KeepAliveSeconds);
        Assert.AreEqual(5, web.KeepAliveCountMax);
        Assert.IsTrue(web.IdentitiesOnly);
        Assert.IsTrue(web.AgentForwarding);
        Assert.AreEqual("bar", web.Environment["FOO"]);
        Assert.AreEqual("a b", web.Environment["BAZ"]);
        StringAssert.EndsWith(web.IdentityFile, "id_web");
        var db = result.Entries.First(e => e.Host.Label == "db");
        Assert.AreEqual("db.internal", db.Host.Address);
        Assert.AreEqual(2, result.Skipped);
        Assert.IsTrue(result.Warnings.Any(w => w.Contains("github.com")));
    }

    [TestMethod]
    public void Putty_reads_registry_export_and_session_file()
    {
        var reg = Write("putty.reg", """
            Windows Registry Editor Version 5.00

            [HKEY_CURRENT_USER\Software\SimonTatham\PuTTY\Sessions\prod%20web]
            "HostName"="alice@web.example.com"
            "PortNumber"=dword:000008ae
            "Protocol"="ssh"
            "PublicKeyFile"="C:\\keys\\web.ppk"
            """);
        var result = new PuTTYImporter().Parse(reg);
        Assert.HasCount(1, result.Entries);
        var host = result.Entries[0].Host;
        Assert.AreEqual("prod web", host.Label);
        Assert.AreEqual("web.example.com", host.Address);
        Assert.AreEqual("alice", host.User);
        Assert.AreEqual(2222, host.Port);
        Assert.AreEqual(@"C:\keys\web.ppk", host.IdentityFile);

        var session = Write("dbserver", "HostName=10.0.0.5\nUserName=root\nPortNumber=2200\n");
        var single = new PuTTYImporter().Parse(session);
        Assert.AreEqual("dbserver", single.Entries[0].Host.Label);
        Assert.AreEqual(2200, single.Entries[0].Host.Port);
    }

    [TestMethod]
    public void Xshell_folder_recursively_imports_with_groups()
    {
        var root = Path.Combine(_dir, "Xshell");
        Write("Xshell/Prod/web.xsh", """
            [CONNECTION]
            Host=10.0.0.20
            Port=22
            Protocol=SSH
            Description=web\nline two
            [CONNECTION:AUTHENTICATION]
            UserName=deploy
            UserKey=C:\keys\web.ppk
            """);
        Write("Xshell/db.xsh", "[CONNECTION]\nHost=db.example\nProtocol=TELNET\n");
        var result = new XshellImporter().Parse(root);
        Assert.HasCount(2, result.Entries);
        var web = result.Entries.First(e => e.Host.Label == "web").Host;
        Assert.AreEqual("Prod", web.Group);
        Assert.AreEqual("deploy", web.User);
        Assert.AreEqual("web\nline two", web.Notes);
        var db = result.Entries.First(e => e.Host.Label == "db").Host;
        Assert.AreEqual(HostProtocol.Telnet, db.Protocol);
        Assert.AreEqual(23, db.Port);
    }

    [TestMethod]
    public void MobaXterm_reads_bookmarks_and_sessions_lines()
    {
        var ini = Write("MobaXterm.ini", """
            [Bookmarks]
            SubRep=Prod\Web
            web=#123#0%10.0.0.30%2222%[deploy]%0%
            [Bookmarks_1]
            SubRep=Lab
            tel=#456#1%10.0.0.31%23%%0%
            """);
        var result = new MobaXtermImporter().Parse(ini);
        Assert.HasCount(2, result.Entries);
        var web = result.Entries.First(e => e.Host.Label == "web").Host;
        Assert.AreEqual("Prod/Web", web.Group);
        Assert.AreEqual("10.0.0.30", web.Address);
        Assert.AreEqual(2222, web.Port);
        Assert.AreEqual("deploy", web.User);
        var tel = result.Entries.First(e => e.Host.Label == "tel").Host;
        Assert.AreEqual(HostProtocol.Telnet, tel.Protocol);

        var lines = Write("plain.mxtsessions", "box=#1#0%box.example%22%root%0%\n");
        var lineResult = new MobaXtermImporter().Parse(lines);
        Assert.HasCount(1, lineResult.Entries);
        Assert.AreEqual("box.example", lineResult.Entries[0].Host.Address);
    }

    [TestMethod]
    public void WinSCP_parses_sections_url_decoding_and_skips_ftp()
    {
        var path = Write("WinSCP.ini", """
            [Sessions\Prod\web]
            HostName=login@secure.example
            PortNumber=2222
            FSProtocol=2
            UserName=ops%2Bteam
            PublicKeyFile=C:%5CKeys%5Cmy%20key.ppk
            [Sessions\FTP]
            HostName=ftp.example
            FSProtocol=5
            """);
        var result = new WinScpImporter().Parse(path);
        Assert.HasCount(1, result.Entries);
        var host = result.Entries[0].Host;
        Assert.AreEqual("web", host.Label);
        Assert.AreEqual("Prod", host.Group);
        Assert.AreEqual("secure.example", host.Address);
        Assert.AreEqual("login", host.User);
        Assert.AreEqual(2222, host.Port);
        Assert.AreEqual(@"C:\Keys\my key.ppk", host.IdentityFile);
        Assert.IsNotEmpty(result.Warnings);
    }

    [TestMethod]
    public void WindTerm_Electerm_Tabby_import_json_and_yaml_sessions()
    {
        var wind = Write("user.sessions", """
            [
              {"session.label":"Web","session.group":"Prod","session.protocol":"SSH","session.target":"deploy@web.example","session.port":2222,"session.identityFile":"C:\\k"},
              {"session.label":"Skip","session.protocol":"Telnet","session.target":"t.example"}
            ]
            """);
        var w = new WindTermImporter().Parse(wind);
        Assert.HasCount(1, w.Entries);
        Assert.AreEqual("Prod", w.Entries[0].Host.Group);
        Assert.AreEqual("web.example", w.Entries[0].Host.Address);
        Assert.AreEqual("deploy", w.Entries[0].Host.User);
        Assert.AreEqual(2222, w.Entries[0].Host.Port);

        var electerm = Write("electerm.json", """
            {
              "bookmarkGroups": [
                {"id":"g1","title":"Work","bookmarkIds":["b1"],"bookmarkGroupIds":["g2"]},
                {"id":"g2","title":"Prod","bookmarkIds":[],"bookmarkGroupIds":[]}
              ],
              "bookmarks": [
                {"id":"b1","title":"App","host":"app.example","port":"2200","username":"me","type":"ssh"},
                {"id":"b2","title":"FTP","host":"f.example","type":"ftp"}
              ]
            }
            """);
        var e = new ElectermImporter().Parse(electerm);
        Assert.HasCount(1, e.Entries);
        Assert.AreEqual("Work", e.Entries[0].Host.Group);
        Assert.AreEqual("app.example", e.Entries[0].Host.Address);
        Assert.AreEqual(2200, e.Entries[0].Host.Port);

        var tabby = Write("config.yaml", """
            profileDefaults:
              ssh:
                options:
                  user: deploy
                  port: 2222
            groups:
              - id: work
                name: Work
              - id: build
                name: Build
                parentGroupId: work
            profiles:
              - type: ssh
                name: Runner
                group: build
                options:
                  host: build.example.test
                  user: builder
              - type: local
                options:
                  command: bash
            """);
        var t = new TabbyImporter().Parse(tabby);
        Assert.HasCount(1, t.Entries);
        Assert.AreEqual("Runner", t.Entries[0].Host.Label);
        Assert.AreEqual("Work/Build", t.Entries[0].Host.Group);
        Assert.AreEqual("build.example.test", t.Entries[0].Host.Address);
        Assert.AreEqual("builder", t.Entries[0].Host.User);
    }

    [TestMethod]
    public void Import_service_adds_dedupes_and_resolves_proxy_jump_alias()
    {
        using var store = ConfigStore.Open(Path.Combine(_dir, "config.db"));
        var catalog = new HostCatalog(store);
        var service = new HostImportService(catalog);
        var config = Write("config", """
            Host jump
              HostName jump.example
              User ops
            Host app
              HostName app.example
              User deploy
              ProxyJump jump
            """);
        var first = service.Import("openssh", config);
        Assert.AreEqual(2, first.Added);
        Assert.AreEqual(1, first.Updated);
        var app = catalog.List().First(h => h.Label == "app");
        var jump = catalog.List().First(h => h.Label == "jump");
        Assert.AreEqual(jump.Id, app.JumpHostId);
        var second = service.Import("openssh", config);
        Assert.AreEqual(0, second.Added);
        Assert.AreEqual(2, second.Skipped);
    }
}

[TestClass]
public sealed class SshConfigSyncTests
{
    private string _dir = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-sshconfig-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public void Sync_preserves_user_blocks_writes_managed_block_before_wildcard_and_creates_backup()
    {
        using var store = ConfigStore.Open(Path.Combine(_dir, "config.db"));
        var catalog = new HostCatalog(store);
        var configPath = Path.Combine(_dir, "config");
        var original = """
            # my comment
            Host userbox
                HostName 10.0.0.50
                User me

            Host *
                ServerAliveInterval 30
            """;
        File.WriteAllText(configPath, original);
        var service = new SshConfigSyncService(catalog, store);
        var first = service.Sync(configPath);
        Assert.AreEqual(1, first.Imported);
        var imported = catalog.List().Single(h => h.Label == "userbox");
        Assert.AreEqual("10.0.0.50", imported.Address);

        // Edit imported host in catalog and add a new app-created host; both should be exported into managed block.
        catalog.Update(imported with { User = "newme", Port = 2201 });
        var own = catalog.Add(new Host { Label = "appbox", Address = "app.example", Port = 22, User = "deploy", KeepAliveSeconds = 60 });
        var second = service.Sync(configPath);
        Assert.IsGreaterThanOrEqualTo(1, second.Exported);
        Assert.IsNotNull(second.BackupPath);
        Assert.IsTrue(File.Exists(configPath + ".attoy-backup"));
        var text = File.ReadAllText(configPath);
        StringAssert.Contains(text, "# my comment");
        StringAssert.Contains(text, "Host userbox");
        StringAssert.Contains(text, SshConfigSyncService.BeginMarker);
        StringAssert.Contains(text, "Host appbox");
        StringAssert.Contains(text, "ServerAliveInterval 60");
        Assert.IsLessThan(text.IndexOf("Host *", StringComparison.Ordinal), text.IndexOf(SshConfigSyncService.BeginMarker, StringComparison.Ordinal));
        // user-managed block stays untouched (not overwritten by app edit)
        StringAssert.Contains(text, "User me");

        // Delete app-created host from catalog; managed block entry must be removed.
        catalog.Delete(own.Id);
        var third = service.Sync(configPath);
        var after = File.ReadAllText(configPath);
        Assert.DoesNotContain("Host appbox", after);
        StringAssert.Contains(after, "Host userbox");
        // User-managed blocks keep file values on conflict (file wins).
        Assert.AreEqual("me", catalog.Get(imported.Id)!.User);
    }

    [TestMethod]
    public void Hosts_page_import_and_sync_report_status_and_reload_list()
    {
        using var store = ConfigStore.Open(Path.Combine(_dir, "config.db"));
        var catalog = new HostCatalog(store);
        var settings = new SettingsService(store);
        var services = new Attoy.App.Services.AppServices(store, settings, catalog, _dir);
        var vm = new HostsPageViewModel(catalog, imports: services.Imports, sshConfigSync: services.SshConfigSync);
        var reg = Path.Combine(_dir, "putty.reg");
        File.WriteAllText(reg, "Windows Registry Editor Version 5.00\n[HKEY_CURRENT_USER\\Software\\SimonTatham\\PuTTY\\Sessions\\box]\n\"HostName\"=\"box.example\"\n");
        vm.ImportFile(reg);
        Assert.HasCount(1, vm.FilteredHosts);
        StringAssert.Contains(vm.ImportStatusMessage, "新增 1");
        var config = Path.Combine(_dir, "config");
        File.WriteAllText(config, "Host other\n  HostName other.example\n");
        vm.SyncSshConfig(config);
        Assert.HasCount(2, vm.FilteredHosts);
        StringAssert.Contains(vm.ImportStatusMessage, "SSH Config 同步完成");
        services.Dispose();
    }
}

[TestClass]
public sealed class ExcelHostDirectoryTests
{
    private string _dir = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-xlsx-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public void Excel_roundtrip_export_import_with_dedupe_and_validation()
    {
        var path = Path.Combine(_dir, "hosts.xlsx");
        var hosts = new List<Host>
        {
            new() { Label = "web", Address = "web.example", Group = "prod/web", Port = 2222, User = "deploy", Tags = ["prod", "web"], Notes = "primary", StartFolder = "/srv", LoginCommand = "cd app" },
            new() { Label = "tel", Address = "tel.example", Protocol = HostProtocol.Telnet, Port = 23 },
        };
        ExcelHostDirectory.Export(hosts, path);
        Assert.IsTrue(File.Exists(path));
        var parsed = new ExcelHostImporter().Parse(path);
        Assert.HasCount(2, parsed.Entries);
        var web = parsed.Entries.First(e => e.Host.Label == "web").Host;
        Assert.AreEqual("web.example", web.Address);
        Assert.AreEqual(2222, web.Port);
        Assert.AreEqual("deploy", web.User);
        Assert.AreEqual("prod/web", web.Group);
        Assert.HasCount(2, web.Tags);
        Assert.AreEqual("/srv", web.StartFolder);
        var tel = parsed.Entries.First(e => e.Host.Label == "tel").Host;
        Assert.AreEqual(HostProtocol.Telnet, tel.Protocol);
        Assert.AreEqual(23, tel.Port);

        using var store = ConfigStore.Open(Path.Combine(_dir, "config.db"));
        var catalog = new HostCatalog(store);
        var service = new HostImportService(catalog);
        var result = service.Import("excel", path);
        Assert.AreEqual(2, result.Added);
        var again = service.Import("excel", path);
        Assert.AreEqual(0, again.Added);
        Assert.AreEqual(2, again.Skipped);
    }

    [TestMethod]
    public void Excel_import_reports_invalid_rows_and_headers()
    {
        var path = Path.Combine(_dir, "bad.xlsx");
        ExcelHostDirectory.WriteRows(path, new List<IReadOnlyList<string>>
        {
            ExcelHostDirectory.Columns,
            new[] { "", "missing", "", "22", "u", "SSH", "Auto", "", "", "", "", "" },
            new[] { "g", "web", "web.example", "22", "u", "unknownproto", "Auto", "", "", "", "", "" },
            new[] { "g", "ok", "ok.example", "2200", "u", "SSH", "密码", "", "", "", "", "" },
        });
        var parsed = ExcelHostDirectory.Parse(path);
        Assert.HasCount(1, parsed.Entries);
        Assert.AreEqual(2, parsed.Skipped);
        Assert.IsNotEmpty(parsed.Warnings);
        Assert.AreEqual(Attoy.Core.Hosts.HostAuthMethod.Password, parsed.Entries[0].Host.AuthMethod);
    }
}
