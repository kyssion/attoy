using Attoy.App.ViewModels;
using Attoy.Protocols.Ssh;

namespace Attoy.Tests.App;

[TestClass]
public sealed class KnownHostsPageViewModelTests
{
    private const string KeyA = "AAAAC3NzaC1lZDI1NTE5AAAAIAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private const string KeyB = "AAAAC3NzaC1lZDI1NTE5AAAAIKqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqo=";

    private string _dir = null!;
    private string _path = null!;
    private KnownHostsStore _store = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-kh-vm-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _path = Path.Combine(_dir, "known_hosts");
        _store = new KnownHostsStore(_path);
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public void Empty_file_shows_empty_state()
    {
        var vm = new KnownHostsPageViewModel(_store);
        Assert.IsEmpty(vm.Entries);
        Assert.IsEmpty(vm.FilteredEntries);
        Assert.IsFalse(vm.HasEntries);
        Assert.IsFalse(vm.HasSelection);
        Assert.IsNull(vm.SelectedEntry);
        Assert.AreEqual(_path, vm.KnownHostsPath);
        StringAssert.Contains(vm.EmptyListText, "还没有");
    }

    [TestMethod]
    public void Entries_expose_fingerprint_marker_and_search_filters()
    {
        _store.Trust("example.com", 22, "ssh-ed25519", KeyA, "primary git");
        _store.Trust("other.test", 2222, "ssh-ed25519", KeyB);
        File.AppendAllText(_path, "@revoked bad.example ssh-ed25519 " + KeyA + "\n");
        var vm = new KnownHostsPageViewModel(_store);
        Assert.HasCount(3, vm.Entries);
        Assert.IsTrue(vm.HasEntries);

        var example = vm.FilteredEntries.First(entry => entry.HostsDisplay == "example.com");
        Assert.AreEqual("已信任", example.MarkerDisplay);
        Assert.IsFalse(example.IsRevoked);
        Assert.AreEqual("ssh-ed25519", example.KeyType);
        Assert.AreEqual(KnownHostsStore.Fingerprint(KeyA), example.Fingerprint);
        Assert.AreEqual("primary git", example.Comment);
        Assert.IsTrue(example.HasComment);
        StringAssert.Contains(example.FlagsDisplay, "第 1 行");

        var revoked = vm.FilteredEntries.First(entry => entry.IsRevoked);
        Assert.AreEqual("bad.example", revoked.HostsDisplay);
        Assert.AreEqual("已撤销", revoked.MarkerDisplay);

        vm.SearchQuery = "revoked";
        Assert.HasCount(1, vm.FilteredEntries);
        Assert.AreEqual("bad.example", vm.FilteredEntries[0].HostsDisplay);
        vm.SearchQuery = "primary git";
        Assert.HasCount(1, vm.FilteredEntries);
        Assert.AreEqual("example.com", vm.FilteredEntries[0].HostsDisplay);
        vm.SearchQuery = KnownHostsStore.Fingerprint(KeyB);
        Assert.HasCount(1, vm.FilteredEntries);
        Assert.AreEqual("[other.test]:2222", vm.FilteredEntries[0].HostsDisplay);
        vm.SearchQuery = "no-such-host";
        Assert.IsEmpty(vm.FilteredEntries);
        Assert.IsFalse(vm.HasEntries);
        StringAssert.Contains(vm.EmptyListText, "没有匹配");
        vm.SearchQuery = "";
        Assert.HasCount(3, vm.FilteredEntries);
    }

    [TestMethod]
    public void Delete_requires_confirmation_then_removes_entry_and_refresh_loads_new_entries()
    {
        _store.Trust("example.com", 22, "ssh-ed25519", KeyA);
        _store.Trust("other.test", 22, "ssh-ed25519", KeyB);
        var vm = new KnownHostsPageViewModel(_store);

        vm.SelectedEntry = vm.FilteredEntries.First(entry => entry.HostsDisplay == "example.com");
        Assert.IsTrue(vm.HasSelection);
        vm.RequestDeleteCommand.Execute(null);
        Assert.IsTrue(vm.IsDeleteConfirming);
        StringAssert.Contains(vm.DeleteConfirmText, "example.com");
        vm.CancelDeleteCommand.Execute(null);
        Assert.IsFalse(vm.IsDeleteConfirming);
        Assert.HasCount(2, vm.Entries);

        vm.RequestDeleteCommand.Execute(null);
        vm.ConfirmDeleteCommand.Execute(null);
        Assert.IsFalse(vm.IsDeleteConfirming);
        Assert.IsNull(vm.SelectedEntry);
        Assert.IsFalse(vm.HasSelection);
        StringAssert.Contains(vm.StatusMessage, "已删除");
        Assert.HasCount(1, vm.Entries);
        Assert.AreEqual("other.test", vm.Entries[0].HostsDisplay);
        Assert.AreEqual(KnownHostStatus.Unknown, _store.Lookup("example.com", 22, "ssh-ed25519", KeyA).Status);

        // External change becomes visible after Refresh.
        _store.Trust("new.test", 22, "ssh-ed25519", KeyA, "added later");
        vm.RefreshCommand.Execute(null);
        Assert.HasCount(2, vm.Entries);
        Assert.IsEmpty(vm.StatusMessage);
        Assert.IsTrue(vm.Entries.Any(entry => entry.HostsDisplay == "new.test" && entry.Comment == "added later"));
    }
}
