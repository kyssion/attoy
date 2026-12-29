using System.Collections.ObjectModel;
using System.Text.Json;
using Attoy.Core.Settings;

namespace Attoy.App.Services;

public sealed record ToolbarItemDefinition(string Id, string Title, string Tooltip, string DefaultZone);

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
    public string Title => Definition.Title;
    public string Tooltip => Definition.Tooltip;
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
        new("new-tab", "新建标签…", "打开新标签选择器", "top-left"),
        new("local", "本地终端", "新建本地终端", "top-left"),
        new("broadcast", "广播输入", "将输入同步发送到当前标签所有窗格", "top-right"),
        new("broadcast-targets", "广播目标…", "选择广播输入目标", "top-right"),
        new("split-columns", "左右分屏", "左右分屏当前终端", "top-right"),
        new("split-rows", "上下分屏", "上下分屏当前终端", "top-right"),
        new("maximize", "最大化/还原", "最大化或还原当前窗格", "top-right"),
        new("close-pane", "关闭窗格", "关闭当前窗格", "top-right"),
        new("files", "文件", "打开或关闭侧边文件面板", "right-top"),
        new("transfer", "传输", "打开传输中心", "right-top"),
        new("monitor", "监控", "打开或关闭当前 SSH 会话监控面板", "right-top"),
        new("processes", "进程", "打开远程进程管理窗口", "right-top"),
        new("dual-pane", "双栏", "打开本地/远程双栏文件窗口", "bottom-left"),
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
    public string IconSize { get; private set; } = "medium";
    public string TerminalToolbarPosition { get; private set; } = "right";
    public string LastError { get; private set; } = string.Empty;
    public event Action? Changed;

    public ToolbarItemState? Find(string id) => Items.FirstOrDefault(item => item.Id == id);
    public bool IsVisible(string id) => Find(id) is { IsVisible: true };

    public bool Move(string id, string zone)
    {
        if (!Zones.Contains(zone)) { LastError = "无效的停靠区域。"; return false; }
        if (Find(id) is not { } item) return false;
        item.Zone = zone;
        item.IsVisible = true;
        PersistAndRefresh();
        return true;
    }

    public bool Hide(string id)
    {
        if (Find(id) is not { } item) return false;
        item.IsVisible = false;
        PersistAndRefresh();
        return true;
    }

    public bool Show(string id)
    {
        if (Find(id) is not { } item) return false;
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
            LastError = "工具栏布局配置损坏，已恢复默认。";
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
            LastError = "保存工具栏布局失败：" + ex.Message;
        }
    }

    private void RefreshZones()
    {
        void Fill(ObservableCollection<ToolbarItemState> target, string zone)
        {
            target.Clear();
            foreach (var item in Items.Where(item => item.IsVisible && item.Zone == zone)) target.Add(item);
        }
        Fill(TopLeftItems, "top-left");
        Fill(TopRightItems, "top-right");
        Fill(BottomLeftItems, "bottom-left");
        Fill(BottomRightItems, "bottom-right");
        Fill(LeftTopItems, "left-top");
        Fill(LeftBottomItems, "left-bottom");
        Fill(RightTopItems, "right-top");
        Fill(RightBottomItems, "right-bottom");
    }
}
