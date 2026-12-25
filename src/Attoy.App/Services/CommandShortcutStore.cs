using System.Text.Json;
using Attoy.Core.Json;
using Attoy.Core.Records;

namespace Attoy.App.Services;

/// <summary>Persists per-command keyboard gesture overrides in the local (non-synced) store.</summary>
public sealed class CommandShortcutStore
{
    private const string LocalKey = "command.shortcuts";
    private readonly IRecordStore _store;

    public CommandShortcutStore(IRecordStore store) => _store = store ?? throw new ArgumentNullException(nameof(store));

    public IReadOnlyDictionary<string, string> Load()
    {
        try
        {
            var bytes = _store.GetLocal(LocalKey);
            if (bytes is null || bytes.Length == 0) return new Dictionary<string, string>(StringComparer.Ordinal);
            var parsed = JsonSerializer.Deserialize<Dictionary<string, string>>(bytes, AttoyJson.Options);
            return parsed is null
                ? new Dictionary<string, string>(StringComparer.Ordinal)
                : new Dictionary<string, string>(parsed, StringComparer.Ordinal);
        }
        catch (Exception)
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }
    }

    public void SetOverride(string commandId, string? gesture)
    {
        var map = new Dictionary<string, string>(Load(), StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(gesture)) map.Remove(commandId);
        else map[commandId] = gesture.Trim();
        var change = new Change { Writer = "command-shortcuts" };
        change.Local[LocalKey] = JsonSerializer.SerializeToUtf8Bytes(map, AttoyJson.Options);
        _store.Commit(change);
    }

    public void Clear()
    {
        var change = new Change { Writer = "command-shortcuts" };
        change.Local[LocalKey] = [];
        _store.Commit(change);
    }
}
