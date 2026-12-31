using System.Collections.ObjectModel;
using System.Text.Json;
using Attoy.Core.Settings;

namespace Attoy.App.Services;

public sealed record ToolbarItemDefinition(string Id, string Title, string Tooltip, string DefaultZone, string Scope = "terminal", string? TitleKey = null, string? TooltipKey = null);

public sealed class ToolbarItemState : CommunityToolkit.Mvvm.ComponentModel.ObservableObject
{
    private string _zone;
    private bool _isVisible;
    public ToolbarItemState(ToolbarItemDefinition definition, string zone, bool visible)
    {
        Definition = definition;
        _zone = zone;
        _isVisible = visible;
    }
    public ToolbarItemDefinition Definition { get; }
    public string Id => Definition.Id;
    public string Title => string.IsNullOrEmpty(Definition.TitleKey) ? Definition.Title : Localization.TCurrent(Definition.TitleKey, Definition.Title);
    public string Tooltip => string.IsNullOrEmpty(Definition.TooltipKey) ? Definition.Tooltip : Localization.TCurrent(Definition.TooltipKey, Definition.Tooltip);
    public string Scope => Definition.Scope;
    public string ScopeLabel => Scope switch
    {
        "window" => Localization.TCurrent("toolbar.scope_window"),
        "sftp" => Localization.TCurrent("toolbar.scope_sftp"),
        _ => Localization.TCurrent("toolbar.scope_terminal"),
    };
    public string Zone { get => _zone; set => SetProperty(ref _zone, value); }
    public bool IsVisible { get => _isVisible; set => SetProperty(ref _isVisible, value); }
}

/// <summary>Docking layout for the terminal workspace toolbar with shared-setting persistence.</summary>
public sealed class ToolbarDockController
{
    public static readonly IReadOnlyList<string> Zones =
    [
        "top-left", "top-right", "left-top", "left-bottom", "right-top", "right-bottom", "bottom-left", "bottom-right",
    ];

    public static readonly IReadOnlyList<ToolbarItemDefinition> Defaults =
    [
        new("new-tab", "", "", "top-left", "terminal", "toolbar.new-tab.title", "toolbar.new-tab.tip"),
        new("local", "", "", "top-left", "terminal", "toolbar.local.title", "toolbar.local.tip"),
        new("broadcast", "", "", "top-right", "terminal", "toolbar.broadcast.title", "toolbar.broadcast.tip"),
        new("broadcast-targets", "", "", "top-right", "terminal", "toolbar.broadcast-targets.title", "toolbar.broadcast-targets.tip"),
        new("split-columns", "", "", "top-right", "terminal", "toolbar.split-columns.title", "toolbar.split-columns.tip"),
        new("split-rows", "", "", "top-right", "terminal", "toolbar.split-rows.title", "toolbar.split-rows.tip"),
        new("maximize", "", "", "top-right", "terminal", "toolbar.maximize.title", "toolbar.maximize.tip"),
        new("close-pane", "", "", "top-right", "terminal", "toolbar.close-pane.title", "toolbar.close-pane.tip"),
        new("files", "", "", "right-top", "terminal", "toolbar.files.title", "toolbar.files.tip"),
        new("transfer", "", "", "right-top", "terminal", "toolbar.transfer.title", "toolbar.transfer.tip"),
        new("monitor", "", "", "right-top", "terminal", "toolbar.monitor.title", "toolbar.monitor.tip"),
        new("processes", "", "", "right-top", "terminal", "toolbar.processes.title", "toolbar.processes.tip"),
        new("dual-pane", "", "", "bottom-left", "terminal", "toolbar.dual-pane.title", "toolbar.dual-pane.tip"),
        new("window.new-tab", "", "", "top-left", "window", "toolbar.window.new-tab.title", "toolbar.window.new-tab.tip"),
        new("window.new-local", "", "", "top-left", "window", "toolbar.window.new-local.title", "toolbar.window.new-local.tip"),
        new("window.new-window", "", "", "top-right", "window", "toolbar.window.new-window.title", "toolbar.window.new-window.tip"),
        new("window.settings", "", "", "top-right", "window", "toolbar.window.settings.title", "toolbar.window.settings.tip"),
        new("window.toggle-theme", "", "", "top-right", "window", "toolbar.window.toggle-theme.title", "toolbar.window.toggle-theme.tip"),
        new("sftp.refresh", "", "", "top-left", "sftp", "toolbar.sftp.refresh.title", "toolbar.sftp.refresh.tip"),
        new("sftp.upload", "", "", "top-left", "sftp", "toolbar.sftp.upload.title", "toolbar.sftp.upload.tip"),
        new("sftp.download", "", "", "top-left", "sftp", "toolbar.sftp.download.title", "toolbar.sftp.download.tip"),
        new("sftp.sudo", "", "", "top-right", "sftp", "toolbar.sftp.sudo.title", "toolbar.sftp.sudo.tip"),
        new("sftp.local", "", "", "top-right", "sftp", "toolbar.sftp.local.title", "toolbar.sftp.local.tip"),
        new("sftp.remote", "", "", "top-right", "sftp", "toolbar.sftp.remote.title", "toolbar.sftp.remote.tip"),
    ];

    private readonly SettingsService? _settings;
    private sealed class Dto
    {
        public Dictionary<string, ItemDto> Items { get; set; } = new(StringComparer.Ordinal);
        public string IconSize { get; set; } = "medium";
        public string TerminalToolbarPosition { get; set; } = "right";
    }
    private sealed class ItemDto
    {
        public string Zone { get; set; } = "top-right";
        public bool Hidden { get; set; }
    }

    public ToolbarDockController(SettingsService? settings = null)
    {
        _settings = settings;
        foreach (var definition in Defaults)
            Items.Add(new ToolbarItemState(definition, definition.DefaultZone, true));
        Load();
    }

    public ObservableCollection<ToolbarItemState> Items { get; } = [];
    public ObservableCollection<ToolbarItemState> TopLeftItems { get; } = [];
    public ObservableCollection<ToolbarItemState> TopRightItems { get; } = [];
    public ObservableCollection<ToolbarItemState> BottomLeftItems { get; } = [];
    public ObservableCollection<ToolbarItemState> BottomRightItems { get; } = [];
    public ObservableCollection<ToolbarItemState> LeftTopItems { get; } = [];
    public ObservableCollection<ToolbarItemState> LeftBottomItems { get; } = [];
    public ObservableCollection<ToolbarItemState> RightTopItems { get; } = [];
    public ObservableCollection<ToolbarItemState> RightBottomItems { get; } = [];
    public ObservableCollection<ToolbarItemState> WindowToolbarItems { get; } = [];
    public ObservableCollection<ToolbarItemState> SftpToolbarItems { get; } = [];
    public string IconSize { get; private set; } = "medium";
    public string TerminalToolbarPosition { get; private set; } = "right";
    public string LastError { get; private set; } = string.Empty;
    public event Action? Changed;

    public ToolbarItemState? Find(string id) => Items.FirstOrDefault(item => item.Id == id);
    public bool IsVisible(string id) => Find(id) is { IsVisible: true };

    public bool Move(string id, string zone)
    {
        if (!Zones.Contains(zone)) { LastError = Localization.TCurrent("toolbar.invalid_zone"); return false; }
        if (Find(id) is not { } item) { LastError = Localization.TCurrent("toolbar.invalid_item"); return false; }
        item.Zone = zone;
        item.IsVisible = true;
        PersistAndRefresh();
        return true;
    }

    public bool Hide(string id)
    {
        if (Find(id) is not { } item) { LastError = Localization.TCurrent("toolbar.invalid_item"); return false; }
        item.IsVisible = false;
        PersistAndRefresh();
        return true;
    }

    public bool Show(string id)
    {
        if (Find(id) is not { } item) { LastError = Localization.TCurrent("toolbar.invalid_item"); return false; }
        item.IsVisible = true;
        PersistAndRefresh();
        return true;
    }

    public void SetIconSize(string size)
    {
        if (size is not ("small" or "medium" or "large")) return;
        IconSize = size;
        PersistAndRefresh();
    }

    public void SetTerminalToolbarPosition(string position)
    {
        if (position is not ("left" or "right")) return;
        TerminalToolbarPosition = position;
        PersistAndRefresh();
    }

    public void Reset()
    {
        foreach (var item in Items)
        {
            var definition = Defaults.First(d => d.Id == item.Id);
            item.Zone = definition.DefaultZone;
            item.IsVisible = true;
        }
        IconSize = "medium";
        TerminalToolbarPosition = "right";
        PersistAndRefresh();
    }

    public void Reload()
    {
        LastError = string.Empty;
        Load();
        RefreshZones();
        Changed?.Invoke();
    }

    private void PersistAndRefresh()
    {
        Save();
        RefreshZones();
        Changed?.Invoke();
    }

    private void Load()
    {
        if (_settings is null) { RefreshZones(); return; }
        try
        {
            var raw = _settings.GetString("toolbar_layout");
            if (string.IsNullOrWhiteSpace(raw) || raw == "{}") { RefreshZones(); return; }
            var dto = JsonSerializer.Deserialize<Dto>(raw, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            if (dto is null) return;
            if (dto.IconSize is "small" or "medium" or "large") IconSize = dto.IconSize;
            if (dto.TerminalToolbarPosition is "left" or "right") TerminalToolbarPosition = dto.TerminalToolbarPosition;
            foreach (var item in Items)
            {
                if (!dto.Items.TryGetValue(item.Id, out var saved)) continue;
                item.Zone = Zones.Contains(saved.Zone) ? saved.Zone : item.Definition.DefaultZone;
                item.IsVisible = !saved.Hidden;
            }
        }
        catch (Exception)
        {
            LastError = Localization.TCurrent("toolbar.corrupt_restored");
            foreach (var item in Items)
            {
                item.Zone = item.Definition.DefaultZone;
                item.IsVisible = true;
            }
        }
        RefreshZones();
    }

    private void Save()
    {
        if (_settings is null) return;
        try
        {
            var dto = new Dto { IconSize = IconSize, TerminalToolbarPosition = TerminalToolbarPosition };
            foreach (var item in Items)
                dto.Items[item.Id] = new ItemDto { Zone = item.Zone, Hidden = !item.IsVisible };
            _settings.Set("toolbar_layout", JsonSerializer.Serialize(dto, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            LastError = string.Empty;
        }
        catch (Exception ex) when (ex is SettingException or Attoy.Core.Records.ConfigConflictException)
        {
            LastError = Localization.FormatCurrent("toolbar.save_failed_format", ex.Message);
        }
    }

    private void RefreshZones()
    {
        void Fill(ObservableCollection<ToolbarItemState> target, string zone)
        {
            target.Clear();
            foreach (var item in Items.Where(item => item.Scope == "terminal" && item.IsVisible && item.Zone == zone)) target.Add(item);
        }
        Fill(TopLeftItems, "top-left");
        Fill(TopRightItems, "top-right");
        Fill(BottomLeftItems, "bottom-left");
        Fill(BottomRightItems, "bottom-right");
        Fill(LeftTopItems, "left-top");
        Fill(LeftBottomItems, "left-bottom");
        Fill(RightTopItems, "right-top");
        Fill(RightBottomItems, "right-bottom");
        void FillScope(ObservableCollection<ToolbarItemState> target, string scope)
        {
            target.Clear();
            foreach (var zone in Zones)
            foreach (var item in Items.Where(item => item.Scope == scope && item.IsVisible && item.Zone == zone))
                target.Add(item);
        }
        FillScope(WindowToolbarItems, "window");
        FillScope(SftpToolbarItems, "sftp");
    }
}
