using System.Text;
using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.Core.Hosts;
using Attoy.Core.Records;
using Attoy.Core.Settings;
using Attoy.Core.Snippets;
using Attoy.Core.Workspaces;
using Attoy.Infrastructure.Storage;

namespace Attoy.Tests.App;

[TestClass]
public sealed class SnippetsFeatureTests
{
    private string _dir = null!;
    private ConfigStore _store = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-snippets-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _store = ConfigStore.Open(Path.Combine(_dir, "config.db"));
    }

    [TestCleanup]
    public void Cleanup()
    {
        _store.Dispose();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public void Catalog_crud_and_validation()
    {
        var catalog = new SnippetCatalog(_store);
        Assert.ThrowsExactly<SnippetValidationException>(() => catalog.Add(new Snippet { Name = "", Command = "ls" }));
        Assert.ThrowsExactly<SnippetValidationException>(() => catalog.Add(new Snippet { Name = "x", Command = "" }));
        var saved = catalog.Add(new Snippet { Name = " disk ", Group = "ops\\disk", Command = "df -h {{path:/}}" });
        Assert.AreEqual("disk", saved.Name);
        Assert.AreEqual("ops/disk", saved.Group);
        Assert.HasCount(1, catalog.List());
        var updated = catalog.Update(saved with { Command = "du -sh {{path:/}}" }, catalog.GetRevision(saved.Id)!);
        Assert.AreEqual("du -sh {{path:/}}", catalog.Get(updated.Id)!.Command);
        Assert.ThrowsExactly<ConfigConflictException>(() => catalog.Update(updated with { Name = "y" }, [1, 2, 3]));
        catalog.Delete(saved.Id);
        Assert.IsEmpty(catalog.List());
    }

    [TestMethod]
    public void Template_variables_extract_and_resolve()
    {
        var vars = SnippetTemplate.ExtractVariables("df -h {{path:/}} && echo {{name}} {{path:ignored}}");
        Assert.HasCount(2, vars);
        Assert.AreEqual("path", vars[0].Name);
        Assert.AreEqual("/", vars[0].DefaultValue);
        Assert.AreEqual("name", vars[1].Name);
        Assert.AreEqual(string.Empty, vars[1].DefaultValue);
        var resolved = SnippetTemplate.Resolve("df -h {{path:/}} && echo {{name}}", new Dictionary<string, string> { ["path"] = "/var", ["name"] = "hi" });
        Assert.AreEqual("df -h /var && echo hi", resolved);
        Assert.AreEqual("df -h / && echo ", SnippetTemplate.Resolve("df -h {{path:/}} && echo {{name}}", null));
    }

    [TestMethod]
    public void Import_export_roundtrip_json_and_plain_text()
    {
        var snippets = new[]
        {
            new Snippet { Name = "disk", Group = "ops", Command = "df -h", SendEnter = true },
            new Snippet { Name = "log", Command = "tail -f {{file:/var/log/syslog}}", SendEnter = false },
        };
        var json = SnippetImportExport.ExportMottyJson(snippets);
        StringAssert.Contains(json, "motty-snippets");
        var imported = SnippetImportExport.Parse(json, "snippets.json");
        Assert.HasCount(2, imported.Snippets);
        Assert.IsFalse(imported.Snippets.First(s => s.Name == "log").SendEnter);

        var bare = SnippetImportExport.Parse("""[{"title":"a","cmd":"uptime"},{"label":"b","text":"whoami"}]""");
        Assert.HasCount(2, bare.Snippets);

        var text = SnippetImportExport.Parse("echo one\necho two\n# comment\n\n");
        Assert.HasCount(2, text.Snippets);
        Assert.AreEqual("echo one", text.Snippets[0].Command);

        var netcatty = SnippetImportExport.Parse("""{"format":"netcatty-snippets","version":2,"snippets":[{"name":"x","command":"ls"}]}""");
        Assert.HasCount(1, netcatty.Snippets);
    }

    [TestMethod]
    public void Page_vm_saves_sends_deletes_and_imports_exports()
    {
        var catalog = new SnippetCatalog(_store);
        var vm = new SnippetsPageViewModel(catalog);
        Snippet? sent = null;
        vm.SendRequested += s => sent = s;
        vm.BeginNewCommand.Execute(null);
        vm.Name = "disk";
        vm.Group = "ops";
        vm.Command = "df -h";
        vm.SaveCommand.Execute(null);
        Assert.IsFalse(vm.HasError, vm.ErrorMessage);
        Assert.HasCount(1, vm.FilteredSnippets);
        vm.SelectedSnippet = vm.FilteredSnippets[0];
        vm.SendSelectedCommand.Execute(null);
        Assert.IsNotNull(sent);
        Assert.AreEqual("df -h", sent.Command);

        var jsonPath = Path.Combine(_dir, "out.json");
        vm.ExportJson(jsonPath);
        Assert.IsTrue(File.Exists(jsonPath));
        var textPath = Path.Combine(_dir, "out.txt");
        vm.ExportPlainText(textPath);
        StringAssert.Contains(File.ReadAllText(textPath), "df -h");

        var importPath = Path.Combine(_dir, "in.json");
        File.WriteAllText(importPath, """[{"name":"uptime","command":"uptime"}]""");
        vm.ImportFile(importPath);
        Assert.HasCount(2, vm.FilteredSnippets);
        StringAssert.Contains(vm.StatusMessage, "已导入 1");

        vm.SelectedSnippet = vm.FilteredSnippets.First(s => s.Name == "uptime");
        vm.RequestDeleteCommand.Execute(null);
        vm.ConfirmDeleteCommand.Execute(null);
        Assert.HasCount(1, vm.FilteredSnippets);
    }
}

[TestClass]
public sealed class WorkspacesFeatureTests
{
    private string _dir = null!;
    private ConfigStore _store = null!;
    private AppServices _services = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-workspaces-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _store = ConfigStore.Open(Path.Combine(_dir, "config.db"));
        _services = new AppServices(_store, new SettingsService(_store), new HostCatalog(_store), _dir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        _services.Dispose();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public void Catalog_validates_terminals_and_known_hosts()
    {
        var host = _services.Hosts.Add(new Host { Label = "web", Address = "web.example", User = "deploy" });
        var catalog = new WorkspaceCatalog(_store);
        var known = new Dictionary<string, string> { [host.Id] = host.Label };
        Assert.ThrowsExactly<WorkspaceValidationException>(() => catalog.Add(new WorkspaceTemplate { Name = "empty" }, known));
        Assert.ThrowsExactly<WorkspaceValidationException>(() => catalog.Add(new WorkspaceTemplate
        {
            Name = "bad", Terminals = [new WorkspaceTerminal { HostId = "host_missing" }]
        }, known));
        var saved = catalog.Add(new WorkspaceTemplate
        {
            Name = "daily",
            Layout = WorkspaceLayout.MainRight,
            Columns = 3,
            Terminals =
            [
                new WorkspaceTerminal { HostId = host.Id, Title = "web", Command = "cd /srv" },
                new WorkspaceTerminal { LocalShell = "zsh" },
            ],
        }, known);
        Assert.AreEqual("daily", saved.Name);
        Assert.HasCount(1, catalog.List());
        var updated = catalog.Update(saved with { Columns = 2 }, catalog.GetRevision(saved.Id)!, known);
        Assert.AreEqual(2, updated.Columns);
        catalog.Delete(saved.Id);
        Assert.IsEmpty(catalog.List());
    }

    [TestMethod]
    public void Page_vm_creates_opens_and_deletes_templates()
    {
        var host = _services.Hosts.Add(new Host { Label = "web", Address = "web.example", User = "deploy" });
        var vm = new WorkspacesPageViewModel(_services.Workspaces, _services.Hosts);
        WorkspaceTemplate? opened = null;
        vm.OpenRequested += t => opened = t;
        vm.BeginNewCommand.Execute(null);
        vm.Name = "daily";
        vm.ColumnsText = "2";
        vm.SelectedLayout = vm.LayoutOptions.First(o => o.Value == WorkspaceLayout.MainBottom);
        vm.SelectedTarget = vm.TargetOptions.First(o => o.Value == "host");
        vm.SelectedHost = vm.HostOptions.First(h => h.Value == host.Id);
        vm.TerminalTitle = "web";
        vm.TerminalCommand = "cd /srv";
        vm.AddTerminalCommand.Execute(null);
        Assert.HasCount(1, vm.EditorTerminals);
        vm.SelectedTarget = vm.TargetOptions.First(o => o.Value == "local");
        vm.LocalShell = "zsh";
        vm.AddTerminalCommand.Execute(null);
        Assert.HasCount(2, vm.EditorTerminals);
        vm.SaveCommand.Execute(null);
        Assert.IsFalse(vm.HasError, vm.ErrorMessage);
        Assert.HasCount(1, vm.Templates);
        vm.SelectedTemplate = vm.Templates[0];
        vm.OpenSelectedCommand.Execute(null);
        Assert.IsNotNull(opened);
        Assert.HasCount(2, opened.Terminals);
        vm.RequestDeleteCommand.Execute(null);
        vm.ConfirmDeleteCommand.Execute(null);
        Assert.IsEmpty(vm.Templates);
    }

    [TestMethod]
    public async Task Main_window_opens_local_workspace_creates_tabs_and_palette_lists_items()
    {
        _services.Hosts.Add(new Host { Label = "web", Address = "web.example", User = "deploy" });
        _services.Workspaces.Add(new WorkspaceTemplate
        {
            Name = "local-only",
            Terminals = [new WorkspaceTerminal { LocalShell = "sh", Title = "tpl-local" }],
        });
        _services.Snippets.Add(new Snippet { Name = "disk", Command = "df -h" });
        using var vm = new MainWindowViewModel(_services);
        Assert.IsTrue(vm.NavItems.First(i => i.Id == "snippets").IsVisibleInNav);
        Assert.IsTrue(vm.NavItems.First(i => i.Id == "workspaces").IsVisibleInNav);
        Assert.IsTrue(vm.NavItems.First(i => i.Id == "monitor").IsVisibleInNav);
        Assert.IsTrue(vm.FilteredNavItems.Any(i => i.Id == "session-logs"));
        Assert.IsTrue(vm.FilteredNavItems.Any(i => i.Id == "monitor"));
        Assert.IsTrue(vm.FilteredNavItems.Any(i => i.Id == "notes"));
        vm.SelectCommand.Execute("notes");
        Assert.IsInstanceOfType<NotesPanelViewModel>(vm.CurrentPage);
        vm.OpenCommandPalette();
        Assert.IsTrue(vm.FilteredPaletteItems.Any(i => i.Title.Contains("本地") || i.Kind == "页面" && i.Title == "前往：工作区"));
        Assert.IsTrue(vm.FilteredPaletteItems.Any(i => i.Title.Contains("发送快捷命令：disk")));
        vm.CloseCommandPalette();

        var template = _services.Workspaces.List().Single();
        await vm.OpenWorkspaceTemplateAsync(template);
        Assert.HasCount(1, vm.Workspace.Tabs);
        Assert.AreEqual("tpl-local", vm.Workspace.Tabs[0].TabTitle);
        vm.Workspace.CloseAll();
    }
}

[TestClass]
public sealed class HostOrganizationTests
{
    private string _dir = null!;
    private ConfigStore _store = null!;
    private HostCatalog _catalog = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-hostorg-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _store = ConfigStore.Open(Path.Combine(_dir, "config.db"));
        _catalog = new HostCatalog(_store);
        _catalog.Add(new Host { Label = "web1", Address = "web1.example", Group = "prod/web", Tags = ["prod", "web"] });
        _catalog.Add(new Host { Label = "web2", Address = "web2.example", Group = "prod/web", Tags = ["prod"], Protocol = HostProtocol.Ssh });
        _catalog.Add(new Host { Label = "db1", Address = "db1.example", Group = "prod/db", Tags = ["prod", "db"], Protocol = HostProtocol.Ssh });
        _catalog.Add(new Host { Label = "lab1", Address = "lab1.example", Group = "lab", Tags = ["lab"], Protocol = HostProtocol.Telnet });
    }

    [TestCleanup]
    public void Cleanup()
    {
        _store.Dispose();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public void Filters_sort_and_batch_move_delete_work()
    {
        var vm = new HostsPageViewModel(_catalog);
        Assert.HasCount(4, vm.FilteredHosts);
        vm.SelectedGroupFilter = vm.GroupFilterOptions.First(o => o.Value == "prod");
        Assert.HasCount(3, vm.FilteredHosts);
        vm.SelectedGroupFilter = vm.GroupFilterOptions.First(o => o.Value == "prod/web");
        Assert.HasCount(2, vm.FilteredHosts);
        vm.SelectedGroupFilter = vm.GroupFilterOptions.First(o => o.Value == "");
        vm.SelectedTagFilter = vm.TagFilterOptions.First(o => o.Value == "db");
        Assert.HasCount(1, vm.FilteredHosts);
        vm.SelectedTagFilter = vm.TagFilterOptions.First(o => o.Value == "");
        vm.SelectedProtocolFilter = vm.ProtocolFilterOptions.First(o => o.Value == "Telnet");
        Assert.HasCount(1, vm.FilteredHosts);
        vm.SelectedProtocolFilter = vm.ProtocolFilterOptions.First(o => o.Value == "");

        vm.SelectedSortOption = vm.SortOptions.First(o => o.Value == "name");
        vm.SortDescending = true;
        Assert.AreEqual("web2", vm.FilteredHosts[0].Label);
        vm.SortDescending = false;
        Assert.AreEqual("db1", vm.FilteredHosts[0].Label);

        vm.SelectAllVisibleCommand.Execute(null);
        vm.BatchGroup = "ops\\moved";
        vm.BatchMoveGroupCommand.Execute(null);
        Assert.HasCount(4, vm.FilteredHosts);
        Assert.IsTrue(_catalog.List().All(h => h.Group == "ops/moved"));
        Assert.HasCount(1, vm.GroupFilterOptions.Where(o => o.Value == "ops"));
        Assert.IsTrue(vm.GroupFilterOptions.Any(o => o.Value == "ops/moved"));

        vm.SelectAllVisibleCommand.Execute(null);
        vm.RequestBatchDeleteCommand.Execute(null);
        vm.ConfirmBatchDeleteCommand.Execute(null);
        Assert.IsEmpty(_catalog.List());
    }
}
