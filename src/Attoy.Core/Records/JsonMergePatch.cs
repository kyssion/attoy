using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Attoy.Core.Records;

/// <summary>
/// JSON merge/diff helpers used for lossless field updates of records and local values.
/// Mirrors Motty's configstore patchJSON: objects are patched recursively, arrays are
/// atomic values, and unknown fields survive an update made by an older writer.
/// </summary>
public static class JsonMergePatch
{
    /// <summary>
    /// Applies the difference between <paramref name="before"/> and <paramref name="after"/>
    /// to <paramref name="current"/>. Returns <paramref name="current"/> (normalized to an
    /// empty array only when a deletion reaches the top level, which callers treat as conflict)
    /// when there is nothing to change. Throws <see cref="ConfigConflictException"/> when the
    /// current value matches neither side and would lose an unread edit.
    /// </summary>
    public static byte[] ApplyPatch(byte[] current, byte[] before, byte[] after)
    {
        var result = PatchNode(current, before, after);
        return result ?? throw new ConfigConflictException("a record cannot be deleted by a patch");
    }

    public static bool SameJson(byte[]? left, byte[]? right)
    {
        if (IsEmpty(left) && IsEmpty(right)) return true;
        if (left is null || right is null) return false;
        if (left.AsSpan().SequenceEqual(right)) return true;
        try
        {
            return JsonNode.DeepEquals(JsonNode.Parse(left), JsonNode.Parse(right));
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool IsEmpty(byte[]? value) => value is null || value.Length == 0;

    private static bool BytesEqual(byte[]? left, byte[]? right)
    {
        if (IsEmpty(left) && IsEmpty(right)) return true;
        if (left is null || right is null) return false;
        return left.AsSpan().SequenceEqual(right);
    }

    private static bool IsJsonZero(byte[] raw)
    {
        var text = Encoding.UTF8.GetString(raw).Trim();
        return text is "null" or "false" or "0" or "\"\"" or "[]" or "{}";
    }

    /// <summary>Returns nil (C# null) for "record/field absent"; raw JSON bytes otherwise.</summary>
    private static Dictionary<string, byte[]>? TryAsObject(byte[]? raw)
    {
        if (IsEmpty(raw)) return null;
        try
        {
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            var map = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            foreach (var property in doc.RootElement.EnumerateObject())
                map[property.Name] = Encoding.UTF8.GetBytes(property.Value.GetRawText());
            return map;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static byte[]? PatchNode(byte[]? current, byte[]? before, byte[]? after)
    {
        if (BytesEqual(before, after)) return current;

        var oldObj = TryAsObject(before);
        var nextObj = TryAsObject(after);
        var liveObj = TryAsObject(current);

        if (oldObj is not null && oldObj.Count == 0 && IsEmpty(after) && liveObj is not null)
        {
            // An optional object containing only unknown fields projects as {}.
            // Omitting that empty projection is not an instruction to erase it.
            return current;
        }

        if (oldObj is not null && nextObj is not null && liveObj is not null)
        {
            var changed = false;
            foreach (var key in oldObj.Keys.ToList())
            {
                if (nextObj.ContainsKey(key)) continue;
                var liveValue = liveObj.GetValueOrDefault(key);
                var value = PatchNode(liveValue, oldObj[key], null);
                if (value is null)
                {
                    if (liveObj.Remove(key)) changed = true;
                }
                else if (!BytesEqual(liveValue, value))
                {
                    liveObj[key] = value;
                    changed = true;
                }
            }
            foreach (var (key, nextValue) in nextObj.ToList())
            {
                var oldValue = oldObj.GetValueOrDefault(key);
                if (BytesEqual(oldValue, nextValue)) continue;
                var liveValue = liveObj.GetValueOrDefault(key);
                var patched = PatchNode(liveValue, oldValue, nextValue);
                if (patched is not null && !BytesEqual(liveValue, patched))
                {
                    liveObj[key] = patched;
                    changed = true;
                }
            }
            return changed ? SerializeObject(liveObj) : (current ?? []);
        }

        if (BytesEqual(current, after)) return current;
        if (BytesEqual(current, before)) return after;
        if (SameJson(before, after)) return current;
        if (SameJson(current, after)) return current;
        if (!SameJson(current, before) && !(IsEmpty(before) && IsJsonZero(current ?? [])))
            throw new ConfigConflictException("configuration changed; reload before saving");
        return after;
    }

    private static byte[] SerializeObject(Dictionary<string, byte[]> map)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            foreach (var (key, raw) in map)
            {
                writer.WritePropertyName(key);
                using var doc = JsonDocument.Parse(raw);
                doc.RootElement.WriteTo(writer);
            }
            writer.WriteEndObject();
        }
        return stream.ToArray();
    }
}
