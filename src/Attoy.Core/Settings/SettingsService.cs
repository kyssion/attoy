using System.Text;
using System.Text.Json;
using Attoy.Core.Json;
using Attoy.Core.Records;

namespace Attoy.Core.Settings;

/// <summary>
/// Typed access to shared and device-local settings stored as records
/// (<c>kind="setting"</c> and <c>kind="device-setting"</c>). Writes are guarded by
/// the current stored payload, so a stale edit fails with
/// <see cref="ConfigConflictException"/> instead of overwriting a concurrent change.
/// </summary>
public sealed class SettingsService
{
    private readonly IRecordStore _store;
    private readonly SettingsRegistry _registry;

    public SettingsService(IRecordStore store, SettingsRegistry? registry = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _registry = registry ?? SettingsRegistry.CreateDefault();
    }

    public SettingsRegistry Registry => _registry;

    public static string RecordKind(SettingScope scope) =>
        scope == SettingScope.Shared ? RecordKinds.Setting : RecordKinds.DeviceSetting;

    /// <summary>Raw stored JSON, or the registered default when absent/deleted.</summary>
    public byte[] GetRaw(string key)
    {
        var definition = _registry.Get(key);
        var record = _store.GetRecord(RecordKind(definition.Scope), key);
        if (record is null || record.Deleted || record.Payload is null)
            return Encoding.UTF8.GetBytes(definition.DefaultJson);
        ValidateJson(definition, record.Payload);
        return record.Payload;
    }

    public T Get<T>(string key)
    {
        var raw = GetRaw(key);
        try
        {
            return JsonSerializer.Deserialize<T>(raw, AttoyJson.Options)
                ?? throw new SettingException($"setting {key} is null");
        }
        catch (JsonException ex)
        {
            throw new SettingException($"setting {key} cannot be read as {typeof(T).Name}: {ex.Message}");
        }
    }

    public bool GetBool(string key) => Get<bool>(key);
    public int GetInt(string key) => Get<int>(key);
    public string GetString(string key) => Get<string>(key);

    /// <summary>Sets a registered setting, replacing the current value after checking it has not changed.</summary>
    public void Set<T>(string key, T value)
    {
        var definition = _registry.Get(key);
        var payload = SerializeChecked(definition, value);
        SetPayload(key, definition, payload);
    }

    /// <summary>Sets raw JSON for a registered setting (validated against its definition).</summary>
    public void SetJson(string key, byte[] json)
    {
        var definition = _registry.Get(key);
        var copy = json.ToArray();
        ValidateJson(definition, copy);
        SetPayload(key, definition, copy);
    }

    /// <summary>Removes the stored value; reads fall back to the default.</summary>
    public void Reset(string key)
    {
        var definition = _registry.Get(key);
        var kind = RecordKind(definition.Scope);
        var current = _store.GetRecord(kind, key);
        var expected = current is { Deleted: false } ? current.Payload : null;
        var change = new Change { Writer = "settings" };
        change.Delete.Add(new RecordKey(kind, key));
        change.Expected[new RecordKey(kind, key)] = expected;
        _store.Commit(change);
    }

    /// <summary>All registered settings serialized as raw JSON.</summary>
    public IReadOnlyDictionary<string, byte[]> GetAllRaw()
    {
        var result = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var definition in _registry.All)
            result[definition.Key] = GetRaw(definition.Key);
        return result;
    }

    private void SetPayload(string key, SettingDefinition definition, byte[] payload)
    {
        var kind = RecordKind(definition.Scope);
        var current = _store.GetRecord(kind, key);
        var expected = current is { Deleted: false } ? current.Payload : null;
        var change = new Change
        {
            Writer = "settings",
            Put = { new RecordEntry { Kind = kind, Id = key, Payload = payload } },
        };
        change.Expected[new RecordKey(kind, key)] = expected;
        _store.Commit(change);
    }

    private static byte[] SerializeChecked<T>(SettingDefinition definition, T value)
    {
        byte[] payload;
        try
        {
            payload = JsonSerializer.SerializeToUtf8Bytes(value, AttoyJson.Options);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            throw new SettingException($"setting {definition.Key} cannot be serialized: {ex.Message}");
        }
        ValidateJson(definition, payload);
        return payload;
    }

    private static void ValidateJson(SettingDefinition definition, byte[] payload)
    {
        if (payload.Length > ConfigLimits.MaxPayload)
            throw new SettingException($"setting {definition.Key} is too large");
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(payload);
        }
        catch (JsonException ex)
        {
            throw new SettingException($"setting {definition.Key} has invalid JSON: {ex.Message}");
        }
        using (document)
        {
            var root = document.RootElement;
            var ok = definition.Type switch
            {
                SettingType.Boolean => root.ValueKind is JsonValueKind.True or JsonValueKind.False,
                SettingType.Integer => root.ValueKind == JsonValueKind.Number && root.TryGetInt64(out _),
                SettingType.Number => root.ValueKind == JsonValueKind.Number,
                SettingType.String => root.ValueKind == JsonValueKind.String,
                SettingType.StringArray => root.ValueKind == JsonValueKind.Array &&
                    root.EnumerateArray().All(item => item.ValueKind == JsonValueKind.String),
                SettingType.Object => root.ValueKind == JsonValueKind.Object,
                _ => false,
            };
            if (!ok)
                throw new SettingException($"setting {definition.Key} expects {definition.Type}");

            if (definition.Type == SettingType.String && definition.AllowedStrings is { } allowed)
            {
                var text = root.GetString()!;
                if (!allowed.Contains(text, StringComparer.Ordinal))
                    throw new SettingException($"setting {definition.Key} must be one of: {string.Join(", ", allowed)}");
            }
            if (definition.Type == SettingType.Integer)
            {
                var number = root.GetInt64();
                if (definition.MinInteger is { } min && number < min)
                    throw new SettingException($"setting {definition.Key} must be >= {min}");
                if (definition.MaxInteger is { } max && number > max)
                    throw new SettingException($"setting {definition.Key} must be <= {max}");
            }
        }
    }
}
