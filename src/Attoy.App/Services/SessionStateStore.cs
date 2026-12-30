using System.Text.Json;
using Attoy.Core.Json;
using Attoy.Core.Records;
using Attoy.Infrastructure.Storage;

namespace Attoy.App.Services;

/// <summary>Serializable state of one terminal pane for session restore.</summary>
public sealed record SessionPaneState(
    string Kind,
    string? HostId = null,
    string? ShellId = null,
    string? Directory = null,
    string? Title = null,
    IReadOnlyList<SessionPaneState>? Tabs = null,
    int ActiveTabIndex = 0);

/// <summary>Serializable state of one workspace tab (panes, styling and lock flag).</summary>
public sealed record SessionTabState(
    IReadOnlyList<SessionPaneState> Panes,
    int ActivePaneIndex = 0,
    string? ColorTag = null,
    bool IsLocked = false,
    string SplitOrientation = "Columns",
    bool IsMaximized = false,
    double ColumnRatio = 0.5,
    double RowRatio = 0.5,
    string Layout = "Automatic",
    int GridColumns = 2);

/// <summary>Persisted workspace intent: tabs in order and the selected tab index.</summary>
public sealed record SessionState(IReadOnlyList<SessionTabState> Tabs, int SelectedIndex = -1);

/// <summary>Stores workspace tab intents in the local (non-synced) config table.</summary>
public sealed class SessionStateStore
{
    public const string LocalKey = "session_state";
    private readonly ConfigStore _store;

    public SessionStateStore(ConfigStore store) => _store = store;

    public SessionState? Load()
    {
        var raw = _store.GetLocal(LocalKey);
        if (raw is null || raw.Length == 0) return null;
        try
        {
            return JsonSerializer.Deserialize<SessionState>(raw, AttoyJson.Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public void Save(SessionState state)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(state, AttoyJson.Options);
        var change = new Change { Writer = "session" };
        change.Local[LocalKey] = bytes;
        _store.Commit(change);
    }

    public void Clear()
    {
        var change = new Change { Writer = "session" };
        change.Local[LocalKey] = [];
        _store.Commit(change);
    }
}
