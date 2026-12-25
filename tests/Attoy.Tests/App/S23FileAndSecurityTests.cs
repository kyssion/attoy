using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.Core.Hosts;
using Attoy.Core.Records;
using Attoy.Core.Settings;
using Attoy.Infrastructure.Storage;

namespace Attoy.Tests.App;

[TestClass]
public sealed class FileSearchAndArchiveTests
{
    private string _dir = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-filesearch-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private void Write(string relative, string content = "x")
    {
        var path = Path.Combine(_dir, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    [TestMethod]
    public async Task Recursive_search_matches_nested_files_skips_hidden_and_symlinks()
    {
        Write("needle.txt");
        Write("sub/needle-2.log");
        Write("sub/deeper/needle-3.txt");
        Write(".hidden/needle-hidden.txt");
        Write("other.txt");
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(_dir, "linkdir"), Path.Combine(_dir, "sub"));
        }
        catch (Exception) { }
        var backend = new LocalFileBackend();
        var result = await FileSearchService.SearchAsync(backend, _dir, "needle");
        Assert.IsGreaterThanOrEqualTo(3, result.Matches.Count);
        Assert.IsTrue(result.Matches.Any(m => m.Name == "needle.txt"));
        Assert.IsTrue(result.Matches.Any(m => m.Name == "needle-3.txt"));
        Assert.IsFalse(result.Matches.Any(m => m.Name == "needle-hidden.txt"));
        Assert.IsGreaterThan(0, result.Scanned);
        Assert.IsGreaterThanOrEqualTo(3, result.Directories);
        Assert.IsFalse(result.Truncated);
        var hidden = await FileSearchService.SearchAsync(backend, _dir, "needle", includeHidden: true);
        Assert.IsTrue(hidden.Matches.Any(m => m.Name == "needle-hidden.txt"));
        var empty = await FileSearchService.SearchAsync(backend, _dir, " ");
        Assert.IsEmpty(empty.Matches);
    }

    [TestMethod]
    public async Task Browser_subfolder_search_shows_results_and_opens_parent()
    {
        Write("alpha/needle-one.txt");
        Write("beta/gamma/needle-two.txt");
        var vm = new FileBrowserViewModel(new LocalFileBackend(), _dir);
        await vm.InitializeAsync();
        vm.SearchQuery = "needle";
        Assert.HasCount(0, vm.FilteredEntries);
        await vm.SearchSubfoldersCommand.ExecuteAsync(null);
        Assert.IsTrue(vm.IsShowingSearchResults);
        Assert.HasCount(2, vm.FilteredEntries);
        StringAssert.Contains(vm.SearchStatus, "找到 2 项");
        var target = vm.FilteredEntries.First(e => e.Name == "needle-two.txt");
        vm.SetSelectedEntries([target]);
        await vm.OpenSelectedResultAsync();
        Assert.IsFalse(vm.IsShowingSearchResults);
        Assert.AreEqual(Path.Combine(_dir, "beta", "gamma"), vm.CurrentPath);
        Assert.IsNotNull(vm.SelectedEntry);
        Assert.AreEqual("needle-two.txt", vm.SelectedEntry!.Name);

        vm.SearchQuery = "nothing-here";
        await vm.SearchSubfoldersCommand.ExecuteAsync(null);
        Assert.HasCount(0, vm.FilteredEntries);
        vm.SearchQuery = "";
        Assert.IsFalse(vm.IsShowingSearchResults);
    }

    [TestMethod]
    public void Download_archive_planner_groups_by_server_and_date()
    {
        var date = new DateTime(2026, 12, 25);
        Assert.AreEqual("/base", DownloadArchivePlanner.Plan("/base", "10.0.0.8", date, false));
        Assert.AreEqual("/base", DownloadArchivePlanner.Plan("/base", null, date, true));
        var path = DownloadArchivePlanner.Plan("/base", "build.example", date, true);
        Assert.AreEqual(Path.Combine("/base", "build.example", "2026-12-25"), path);
        Assert.AreEqual("10.0.0.8_22", DownloadArchivePlanner.SanitizeSegment("10.0.0.8:22"));
        Assert.AreEqual(string.Empty, DownloadArchivePlanner.SanitizeSegment("///"));
    }

    [TestMethod]
    public void Host_key_policy_only_auto_trusts_unknown_when_enabled()
    {
        Assert.IsTrue(HostKeyPolicy.ShouldAutoTrust(true, true));
        Assert.IsFalse(HostKeyPolicy.ShouldAutoTrust(false, true));
        Assert.IsFalse(HostKeyPolicy.ShouldAutoTrust(true, false));
    }
}

[TestClass]
public sealed class PrivacyCleanupTests
{
    private string _dir = null!;
    private ConfigStore _store = null!;
    private AppServices _services = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-privacy-" + Guid.NewGuid().ToString("N"));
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
    public void Settings_toggles_new_options_and_clear_requests_clear_local_data()
    {
        var settings = new SettingsService(_store);
        var vm = new SettingsPageViewModel(settings, _ => { });
        vm.SftpDownloadArchive = true;
        Assert.IsTrue(settings.GetBool("sftp_download_archive"));
        vm.KnownHostsAcceptNew = true;
        Assert.IsTrue(settings.GetBool("known_hosts_accept_new"));

        using var main = new MainWindowViewModel(_services);
        _services.CommandHistory.Add("ls -la", "local");
        var logId = _services.SessionLogs.StartSession("local", "本地终端");
        _services.SessionLogs.EndSession(logId);
        Assert.IsGreaterThan(0, _services.CommandHistory.Count);
        Assert.IsGreaterThan(0, _services.SessionLogs.Count());
        main.ClearCommandHistory();
        main.ClearSessionLogs();
        Assert.AreEqual(0, _services.CommandHistory.Count);
        Assert.AreEqual(0, _services.SessionLogs.Count());
        main.ClearFinishedTransfers();
    }
}

[TestClass]
public sealed class FileEditorAndHistoryTests
{
    private string _dir = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-editor-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public void Codec_detects_encodings_binary_and_newlines_and_roundtrips()
    {
        var utf8Bom = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(System.Text.Encoding.UTF8.GetBytes("hello\r\nworld")).ToArray();
        var d1 = TextFileCodec.Detect(utf8Bom);
        Assert.IsTrue(d1.HasBom);
        Assert.AreEqual("UTF-8 (BOM)", d1.EncodingName);
        Assert.AreEqual("\r\n", d1.NewLine);
        Assert.AreEqual("hello\r\nworld", TextFileCodec.DecodeText(utf8Bom, d1));
        var encoded = TextFileCodec.EncodeText("a\nb\n", d1, d1.NewLine);
        Assert.AreEqual(0xEF, encoded[0]);
        StringAssert.Contains(System.Text.Encoding.UTF8.GetString(encoded, 3, encoded.Length - 3), "\r\n");

        var utf16 = new byte[] { 0xFF, 0xFE }.Concat(System.Text.Encoding.Unicode.GetBytes("hi")).ToArray();
        var d2 = TextFileCodec.Detect(utf16);
        Assert.AreEqual("UTF-16 LE", d2.EncodingName);
        Assert.AreEqual("hi", TextFileCodec.DecodeText(utf16, d2));

        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        var gbk = System.Text.Encoding.GetEncoding("GB18030").GetBytes("中文内容");
        var d3 = TextFileCodec.Detect(gbk);
        Assert.AreEqual("GB18030", d3.EncodingName);
        Assert.AreEqual("中文内容", TextFileCodec.DecodeText(gbk, d3));

        var binary = new byte[] { 1, 2, 0, 3, 4 };
        Assert.IsTrue(TextFileCodec.Detect(binary).IsBinary);
        Assert.AreEqual("\r\n", TextFileCodec.DetectNewLine("a\r\nb"));
        Assert.AreEqual("\n", TextFileCodec.DetectNewLine("a\nb"));
    }

    [TestMethod]
    public async Task Editor_loads_edits_saves_preserves_bom_newlines_and_detects_conflict()
    {
        var path = Path.Combine(_dir, "sample.txt");
        var original = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(System.Text.Encoding.UTF8.GetBytes("one\r\ntwo\r\n")).ToArray();
        await File.WriteAllBytesAsync(path, original);
        var backend = new LocalFileBackend();
        var entry = new Attoy.App.Services.FileEntry("sample.txt", path, original.Length, FileEntryKind.File, "-rw-r--r--", null);
        var vm = new FileEditorViewModel(backend, entry);
        await vm.LoadAsync();
        Assert.IsFalse(vm.HasError, vm.ErrorMessage);
        Assert.AreEqual("UTF-8 (BOM)", vm.EncodingName);
        Assert.AreEqual("CRLF", vm.NewLineLabel);
        Assert.IsFalse(vm.IsReadOnly);
        vm.Text = "one\r\nchanged\r\n";
        Assert.IsTrue(vm.IsDirty);
        await vm.SaveAsync();
        Assert.IsFalse(vm.HasError, vm.ErrorMessage);
        Assert.IsFalse(vm.IsDirty);
        var saved = await File.ReadAllBytesAsync(path);
        Assert.AreEqual(0xEF, saved[0]);
        StringAssert.Contains(System.Text.Encoding.UTF8.GetString(saved, 3, saved.Length - 3), "changed");

        // External modification triggers conflict unless forced.
        await File.WriteAllTextAsync(path, "external");
        vm.Text = "mine";
        await vm.SaveAsync();
        Assert.IsTrue(vm.HasConflict);
        StringAssert.Contains(vm.ErrorMessage, "冲突");
        Assert.AreEqual("external", await File.ReadAllTextAsync(path));
        await vm.ForceSaveAsync();
        Assert.IsFalse(vm.HasConflict);
        Assert.AreEqual("mine", await File.ReadAllTextAsync(path));

        var binaryPath = Path.Combine(_dir, "data.bin");
        await File.WriteAllBytesAsync(binaryPath, [1, 0, 2, 3]);
        var binVm = new FileEditorViewModel(backend, new Attoy.App.Services.FileEntry("data.bin", binaryPath, 4, FileEntryKind.File, "", null));
        await binVm.LoadAsync();
        Assert.IsTrue(binVm.IsReadOnly);
        StringAssert.Contains(binVm.StatusMessage, "二进制");
    }

    [TestMethod]
    public async Task Browser_back_and_forward_history_tracks_navigation()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "a"));
        Directory.CreateDirectory(Path.Combine(_dir, "b"));
        var vm = new FileBrowserViewModel(new LocalFileBackend(), _dir);
        await vm.InitializeAsync();
        Assert.IsFalse(vm.CanGoBack);
        Assert.IsFalse(vm.CanGoForward);
        await vm.NavigateAsync(Path.Combine(_dir, "a"));
        Assert.IsTrue(vm.CanGoBack);
        Assert.IsFalse(vm.CanGoForward);
        await vm.NavigateAsync(Path.Combine(_dir, "b"));
        Assert.AreEqual(Path.Combine(_dir, "b"), vm.CurrentPath);
        await vm.GoBackCommand.ExecuteAsync(null);
        Assert.AreEqual(Path.Combine(_dir, "a"), vm.CurrentPath);
        Assert.IsTrue(vm.CanGoForward);
        await vm.GoBackCommand.ExecuteAsync(null);
        Assert.AreEqual(_dir, vm.CurrentPath);
        Assert.IsFalse(vm.CanGoBack);
        await vm.GoForwardCommand.ExecuteAsync(null);
        Assert.AreEqual(Path.Combine(_dir, "a"), vm.CurrentPath);
        await vm.NavigateAsync(Path.Combine(_dir, "b"));
        Assert.IsFalse(vm.CanGoForward);
        Assert.IsTrue(vm.CanGoBack);
    }
}

[TestClass]
public sealed class ToastPositionAndKeychainTests
{
    private string _dir = null!;
    private ConfigStore _store = null!;
    private AppServices _services = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-toast-" + Guid.NewGuid().ToString("N"));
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
    public void Toast_position_setting_updates_main_window_alignment()
    {
        var settings = new SettingsService(_store);
        var vm = new SettingsPageViewModel(settings, _ => { });
        vm.SelectedToastPosition = vm.ToastPositionOptions.First(o => o.Value == "bottom-left");
        Assert.AreEqual("bottom-left", settings.GetString("toast_position"));
        using var main = new MainWindowViewModel(_services);
        Assert.AreEqual(Avalonia.Layout.HorizontalAlignment.Left, main.ToastHorizontalAlignment);
        Assert.AreEqual(Avalonia.Layout.VerticalAlignment.Bottom, main.ToastVerticalAlignment);
        settings.Set("toast_position", "top-center");
        main.Dispose();
        using var main2 = new MainWindowViewModel(_services);
        Assert.AreEqual(Avalonia.Layout.HorizontalAlignment.Center, main2.ToastHorizontalAlignment);
        Assert.AreEqual(Avalonia.Layout.VerticalAlignment.Top, main2.ToastVerticalAlignment);
    }

    [TestMethod]
    public void Terminal_cd_command_quotes_single_quotes_and_strips_newlines()
    {
        Assert.AreEqual("cd -- '/tmp/a b'", TerminalCdCommand.Build("/tmp/a b"));
        Assert.AreEqual("cd -- '/tmp/it'\\''s'", TerminalCdCommand.Build("/tmp/it's"));
        Assert.AreEqual("cd -- '/tmp/x'", TerminalCdCommand.Build("/tmp/x\nrm -rf /"));
    }

    [TestMethod]
    public void Keychain_reveal_private_key_toggles_and_hides_on_selection_change()
    {
        var vault = Attoy.Security.VaultStore.OpenOrCreate(Path.Combine(_dir, "vault.json"), new Attoy.Security.MemoryKeyStore());
        var catalog = new Attoy.Core.Security.KeychainCatalog(_store);
        var entry = catalog.Add(new Attoy.Core.Security.KeychainEntry { Name = "test", KeyType = "ssh-ed25519", PublicKey = "ssh-ed25519 AAAA test" });
        vault.SetSecret(Attoy.Core.Security.KeychainValidator.VaultName(entry.Id), Attoy.Core.Security.KeychainValidator.SerializeSecret("PRIVATE-KEY-TEXT", "pass"));
        var vm = new KeychainPageViewModel(catalog, vault);
        vm.SelectedEntry = vm.Entries[0];
        Assert.IsFalse(vm.IsPrivateKeyVisible);
        vm.IsPrivateKeyVisible = true;
        Assert.AreEqual("PRIVATE-KEY-TEXT", vm.SelectedPrivateKeyText);
        Assert.AreEqual("隐藏私钥", vm.RevealButtonText);
        vm.IsPrivateKeyVisible = false;
        Assert.AreEqual(string.Empty, vm.SelectedPrivateKeyText);
        vm.SelectedEntry = null;
        Assert.IsFalse(vm.IsPrivateKeyVisible);
    }
}
