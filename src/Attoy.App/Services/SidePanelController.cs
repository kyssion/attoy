using System.Collections.ObjectModel;
using System.Text.Json;
using Attoy.Core.Settings;

namespace Attoy.App.Services;

public sealed record SidePanelDefinition(string Id, string Title, string Glyph);

public sealed class SidePanelState
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Glyph { get; set; } = string.Empty;
    public string Side { get; set; } = "right";
    public bool IsOpen { get; set; }
    public double Width { get; set; } = 360;
    public bool IsDetached { get; set; }
}

/// <summary>Shared registry/state for universal side panels (open/close, side, width, detach/re-dock).</summary>
public sealed class SidePanelController : System.ComponentModel.INotifyPropertyChanged
{
    public static readonly IReadOnlyList<SidePanelDefinition> Definitions =
    [
        new("hosts", Localization.TCurrent("i18n.service.side_panel.hosts"), "🖥"),
        new("files", Localization.TCurrent("i18n.service.side_panel.files"), "📁"),
        new("ai", Localization.TCurrent("i18n.service.side_panel.ai"), "🤖"),
        new("monitor", Localization.TCurrent("i18n.service.side_panel.monitor"), "📈"),
        new("notes", Localization.TCurrent("i18n.service.side_panel.notes"), "📝"),
        new("transfer", Localization.TCurrent("i18n.service.side_panel.transfer"), "🔁"),
        new("session-logs", Localization.TCurrent("i18n.service.side_panel.session_logs"), "🧾"),
    ];

    private readonly SettingsService? _settings;
    private sealed class Dto
    {
        public Dictionary<string, SidePanelState> Panels { get; set; } = new(StringComparer.Ordinal);
    }

    public SidePanelController(SettingsService? settings = null)
    {
        _settings = settings;
        foreach (var definition in Definitions)
        {
            Panels.Add(new SidePanelState
            {
                Id = definition.Id, Title = definition.Title, Glyph = definition.Glyph, Side = "right", Width = 360,
            });
        }
        Load();
    }

    public ObservableCollection<SidePanelState> Panels { get; } = [];
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    public event Action<string, SidePanelState>? ActionRequested;
    public event Action? Changed;
    public string LastError { get; private set; } = string.Empty;

    public SidePanelDefinition? Definition(string id) => Definitions.FirstOrDefault(panel => panel.Id == id);
    public SidePanelState? Find(string id) => Panels.FirstOrDefault(panel => panel.Id == id);
    public bool IsOpen(string id) => Find(id)?.IsOpen == true;
    public string ActiveId => Panels.FirstOrDefault(panel => panel.IsOpen)?.Id ?? string.Empty;
    public bool HasActivePanel => Find(ActiveId) is not null;

    public bool Open(string id, string? side = null)
    {
        var panel = Find(id);
        if (panel is null) return false;
        if (side is "left" or "right") panel.Side = side;
        foreach (var other in Panels) other.IsOpen = other.Id == id;
        PersistAndNotify();
        return true;
    }

    public void Close(string id)
    {
        if (Find(id) is not { } panel) return;
        panel.IsOpen = false;
        PersistAndNotify();
    }

    public void CloseActive()
    {
        if (Find(ActiveId) is { } panel) Close(panel.Id);
    }

    public bool Toggle(string id)
    {
        if (!IsOpen(id)) return Open(id);
        Close(id);
        return true;
    }

    public void SwapSide(string id)
    {
        if (Find(id) is not { } panel) return;
        panel.Side = panel.Side == "left" ? "right" : "left";
        PersistAndNotify();
    }

    public void SetWidth(string id, double width)
    {
        if (Find(id) is not { } panel) return;
        panel.Width = Math.Clamp(width, 240, 760);
        PersistAndNotify();
    }

    public void Detach(string id)
    {
        if (Find(id) is not { } panel) return;
        panel.IsDetached = true;
        panel.IsOpen = true;
        PersistAndNotify();
        ActionRequested?.Invoke(id, panel);
    }

    public void Redock(string id)
    {
        if (Find(id) is not { } panel) return;
        panel.IsDetached = false;
        PersistAndNotify();
        ActionRequested?.Invoke(id, panel);
    }

    public void Reload()
    {
        LastError = string.Empty;
        Load();
        Notify();
    }

    private void PersistAndNotify()
    {
        Save();
        Notify();
    }

    private void Notify()
    {
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(ActiveId)));
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(HasActivePanel)));
        Changed?.Invoke();
    }

    private void Load()
    {
        if (_settings is null) return;
        try
        {
            var raw = _settings.GetString("side_panel_layout");
            if (string.IsNullOrWhiteSpace(raw) || raw == "{}") return;
            var dto = JsonSerializer.Deserialize<Dto>(raw, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            if (dto is null) return;
            foreach (var panel in Panels)
            {
                if (!dto.Panels.TryGetValue(panel.Id, out var saved)) continue;
                panel.Side = saved.Side is "left" ? "left" : "right";
                panel.IsOpen = saved.IsOpen;
                panel.Width = Math.Clamp(saved.Width, 240, 760);
                panel.IsDetached = saved.IsDetached;
            }
            // Only one panel open at a time.
            var open = Panels.Where(panel => panel.IsOpen).Skip(1).ToList();
            foreach (var panel in open) panel.IsOpen = false;
        }
        catch (Exception)
        {
            LastError = Localization.TCurrent("i18n.service.side_panel.layout_corrupt");
            foreach (var panel in Panels) { panel.IsOpen = false; panel.IsDetached = false; panel.Side = "right"; panel.Width = 360; }
        }
    }

    private void Save()
    {
        if (_settings is null) return;
        try
        {
            var dto = new Dto { Panels = Panels.ToDictionary(panel => panel.Id, panel => new SidePanelState
            {
                Id = panel.Id, Side = panel.Side, IsOpen = panel.IsOpen, Width = panel.Width, IsDetached = panel.IsDetached,
            }) };
            _settings.Set("side_panel_layout", JsonSerializer.Serialize(dto, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        }
        catch (Exception ex) when (ex is SettingException or Attoy.Core.Records.ConfigConflictException)
        {
            LastError = Localization.FormatCurrent("i18n.service.side_panel.layout_save_failed", ex.Message);
        }
    }
}
