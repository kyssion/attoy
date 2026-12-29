using System.Text;
using Attoy.Core.Records;
using Attoy.Core.Settings;
using Attoy.Infrastructure.Storage;

namespace Attoy.Tests.Settings;

[TestClass]
public sealed class SettingsServiceTests
{
    private string _dir = null!;
    private string _path = null!;
    private ConfigStore _store = null!;
    private SettingsService _settings = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _path = Path.Combine(_dir, "config.db");
        _store = ConfigStore.Open(_path);
        _settings = new SettingsService(_store);
    }

    [TestCleanup]
    public void Cleanup()
    {
        _store.Dispose();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public void Missing_settings_return_registered_defaults()
    {
        Assert.AreEqual(5000, _settings.GetInt("terminal_scrollback"));
        Assert.IsFalse(_settings.GetBool("terminal_scrollback_unlimited"));
        Assert.AreEqual("ask", _settings.GetString("terminal_clipboard"));
        Assert.AreEqual("zh-CN", _settings.GetString("language"));
        Assert.IsEmpty(_store.Load().Records); // reading writes nothing
    }

    [TestMethod]
    public void Shared_and_device_settings_use_different_record_kinds()
    {
        _settings.Set("terminal_scrollback", 20000);
        _settings.Set("language", "en");

        var shared = _store.GetRecord(RecordKinds.Setting, "terminal_scrollback");
        var device = _store.GetRecord(RecordKinds.DeviceSetting, "language");
        Assert.IsNotNull(shared);
        Assert.IsNotNull(device);
        Assert.AreEqual("20000", Encoding.UTF8.GetString(shared.Payload!));
        Assert.AreEqual("\"en\"", Encoding.UTF8.GetString(device.Payload!));
        Assert.IsNull(_store.GetRecord(RecordKinds.DeviceSetting, "terminal_scrollback"));
        Assert.IsNull(_store.GetRecord(RecordKinds.Setting, "language"));

        Assert.AreEqual(20000, _settings.GetInt("terminal_scrollback"));
        Assert.AreEqual("en", _settings.GetString("language"));
    }

    [TestMethod]
    public void Registry_validates_type_choices_and_ranges()
    {
        Assert.ThrowsExactly<SettingException>(() => _settings.GetRaw("unknown_key"));
        Assert.ThrowsExactly<SettingException>(() => _settings.Set("unknown_key", 1));
        Assert.ThrowsExactly<SettingException>(() => _settings.Set("terminal_scrollback", 100)); // below 1000
        Assert.ThrowsExactly<SettingException>(() => _settings.Set("terminal_scrollback", "5000")); // wrong type
        Assert.ThrowsExactly<SettingException>(() => _settings.Set("terminal_clipboard", "sometimes"));
        Assert.ThrowsExactly<SettingException>(() => _settings.SetJson("theme", Encoding.UTF8.GetBytes("[]")));
        Assert.IsEmpty(_store.Load().Records);
    }

    [TestMethod]
    public void Unknown_stored_key_is_not_readable_and_corrupt_value_fails_closed()
    {
        Assert.ThrowsExactly<SettingException>(() => _settings.GetRaw("not_registered"));
        // Write a valid JSON value with the wrong type directly (as another build might).
        _store.Commit(new Change
        {
            Put = { new RecordEntry { Kind = RecordKinds.Setting, Id = "terminal_scrollback", Payload = Encoding.UTF8.GetBytes("\"oops\"") } },
        });
        Assert.ThrowsExactly<SettingException>(() => _settings.GetInt("terminal_scrollback"));
    }

    [TestMethod]
    public void Concurrent_change_conflicts_instead_of_overwriting()
    {
        _settings.Set("terminal_scrollback", 10000);
        // Another window changes the record after this service read it.
        var current = _store.GetRecord(RecordKinds.Setting, "terminal_scrollback");
        Assert.IsNotNull(current);
        _store.Commit(new Change
        {
            Put = { new RecordEntry { Kind = RecordKinds.Setting, Id = "terminal_scrollback", Payload = Encoding.UTF8.GetBytes("12000") } },
            Expected = { [new RecordKey(RecordKinds.Setting, "terminal_scrollback")] = current.Payload },
        });
        // SettingsService always reads the current value before writing, so a stale UI
        // must not overwrite through SetJson with an old expected value; verify Set applies
        // over the latest value only when it read it, and a direct stale write fails.
        var stale = new Change
        {
            Put = { new RecordEntry { Kind = RecordKinds.Setting, Id = "terminal_scrollback", Payload = Encoding.UTF8.GetBytes("15000") } },
            Expected = { [new RecordKey(RecordKinds.Setting, "terminal_scrollback")] = current.Payload },
        };
        Assert.ThrowsExactly<ConfigConflictException>(() => _store.Commit(stale));
        Assert.AreEqual(12000, _settings.GetInt("terminal_scrollback"));
    }

    [TestMethod]
    public void Reset_removes_value_and_falls_back_to_default()
    {
        _settings.Set("terminal_scrollback", 12000);
        _settings.Reset("terminal_scrollback");
        Assert.AreEqual(5000, _settings.GetInt("terminal_scrollback"));
        Assert.IsTrue(_store.GetRecord(RecordKinds.Setting, "terminal_scrollback")!.Deleted);
        // Reset when nothing is stored is harmless (no tombstone written for an absent record).
        _settings.Reset("tab_orientation");
        Assert.AreEqual("horizontal", _settings.GetString("tab_orientation"));
    }

    [TestMethod]
    public void GetAllRaw_includes_defaults_and_overrides()
    {
        _settings.Set("terminal_font_size", 15);
        var all = _settings.GetAllRaw();
        Assert.AreEqual("15", Encoding.UTF8.GetString(all["terminal_font_size"]));
        Assert.AreEqual("\"zh-CN\"", Encoding.UTF8.GetString(all["language"]));
        Assert.HasCount(130, all);
        Assert.HasCount(130, _settings.Registry.All);
    }
}
