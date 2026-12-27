using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.Core.Hosts;
using Attoy.Core.Settings;
using Attoy.Infrastructure.Storage;

namespace Attoy.Tests.App;

[TestClass]
public sealed class S40EditorPreviewLimitTests
{
    private string _dir = null!;
    private ConfigStore _store = null!;
    private SettingsService _settings = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-s40-preview-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _store = ConfigStore.Open(Path.Combine(_dir, "config.db"));
        _settings = new SettingsService(_store);
    }

    [TestCleanup]
    public void Cleanup()
    {
        _store.Dispose();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public void File_preview_limit_setting_defaults_validates_range_and_dead_ligature_setting_is_removed()
    {
        Assert.AreEqual(20, _settings.GetInt("file_preview_limit_mb"));
        _settings.Set("file_preview_limit_mb", 0);
        Assert.AreEqual(0, _settings.GetInt("file_preview_limit_mb"));
        _settings.Set("file_preview_limit_mb", 10240);
        Assert.AreEqual(10240, _settings.GetInt("file_preview_limit_mb"));
        Assert.ThrowsExactly<SettingException>(() => _settings.Set("file_preview_limit_mb", -1));
        Assert.ThrowsExactly<SettingException>(() => _settings.Set("file_preview_limit_mb", 10241));
        Assert.ThrowsExactly<SettingException>(() => _settings.GetRaw("terminal_ligatures_off"));
        Assert.AreEqual(10240, _settings.GetInt("file_preview_limit_mb"));
    }

    [TestMethod]
    public void Settings_page_persists_preview_limit_and_exposes_it_in_files_search()
    {
        var vm = new SettingsPageViewModel(_settings, _ => { });
        vm.FilePreviewLimitText = "0";
        Assert.AreEqual(0, _settings.GetInt("file_preview_limit_mb"));
        StringAssert.Contains(vm.StatusMessage, "不限制");
        vm.FilePreviewLimitText = "10241";
        Assert.AreEqual(0, _settings.GetInt("file_preview_limit_mb"));
        StringAssert.Contains(vm.StatusMessage, "0–10240");
        vm.FilePreviewLimitText = "64";
        Assert.AreEqual(64, _settings.GetInt("file_preview_limit_mb"));
        StringAssert.Contains(vm.StatusMessage, "64 MB");
        vm.SearchQuery = "文件预览上限";
        Assert.IsTrue(vm.FilteredSettingItems.Any(item => item.CategoryId == "files"));
        Assert.AreEqual("files", vm.SelectedCategory!.Id);
        vm.ResetCurrentCategory();
        Assert.AreEqual(20, _settings.GetInt("file_preview_limit_mb"));
    }

    [TestMethod]
    public async Task Editor_workspace_respects_preview_limit_and_zero_means_unlimited()
    {
        var path = Path.Combine(_dir, "large.txt");
        await File.WriteAllTextAsync(path, new string('x', 2048));
        var entry = new FileEntry("large.txt", path, 2048, FileEntryKind.File, "rw-r--r--", null);
        using var workspace = new EditorWorkspaceViewModel(1024);
        var blocked = await workspace.AddFileAsync(new LocalFileBackend(), entry);
        Assert.IsTrue(blocked.IsReadOnly);
        Assert.IsTrue(blocked.HasError);
        StringAssert.Contains(blocked.ErrorMessage, "超过编辑上限");

        workspace.MaxBytes = 0;
        var allowed = await workspace.AddFileAsync(new LocalFileBackend(), entry);
        Assert.IsFalse(allowed.IsReadOnly);
        Assert.IsFalse(allowed.HasError);
        Assert.HasCount(2048, allowed.Text);
    }

    [TestMethod]
    public async Task File_panel_propagates_preview_limit_and_main_window_applies_setting()
    {
        var panel = new FilePanelViewModel();
        panel.EditorMaxFileBytes = 4096;
        Assert.AreEqual(4096, panel.LocalBrowser.EditorMaxFileBytes);
        var clone = panel.CloneForTab(panel.TransferQueue);
        Assert.AreEqual(4096, clone.EditorMaxFileBytes);
        Assert.AreEqual(4096, clone.LocalBrowser.EditorMaxFileBytes);

        _settings.Set("file_preview_limit_mb", 1);
        var services = new AppServices(_store, _settings, new HostCatalog(_store), _dir);
        using var main = new MainWindowViewModel(services);
        Assert.AreEqual(FileEditorViewModel.LimitBytesFromMiB(1), main.Workspace.FilePanel.EditorMaxFileBytes);
        Assert.AreEqual(1024L * 1024L, main.Workspace.FilePanel.LocalBrowser.EditorMaxFileBytes);
        _settings.Set("file_preview_limit_mb", 0);
        Assert.AreEqual(0, FileEditorViewModel.LimitBytesFromMiB(0));
    }

    [TestMethod]
    public async Task Editor_save_preserves_local_file_unix_permissions()
    {
        if (OperatingSystem.IsWindows()) return;
        var path = Path.Combine(_dir, "mode.txt");
        await File.WriteAllTextAsync(path, "one\n");
        const UnixFileMode mode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        File.SetUnixFileMode(path, mode);
        var vm = new FileEditorViewModel(new LocalFileBackend(),
            new FileEntry("mode.txt", path, 4, FileEntryKind.File, "-rw-------", null));
        await vm.LoadAsync();
        vm.Text = "changed\n";
        await vm.SaveAsync();
        Assert.IsFalse(vm.HasError, vm.ErrorMessage);
        Assert.AreEqual(mode, File.GetUnixFileMode(path));
        Assert.AreEqual("changed\n", await File.ReadAllTextAsync(path));
    }
}
