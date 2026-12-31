using System.Text.Json;
using System.Text.Json.Nodes;

namespace Attoy.Core.Records;

/// <summary>Names one record in the configuration database.</summary>
public readonly record struct RecordKey(string Kind, string Id) : IComparable<RecordKey>
{
    public int CompareTo(RecordKey other)
    {
        var kind = string.CompareOrdinal(Kind, other.Kind);
        return kind != 0 ? kind : string.CompareOrdinal(Id, other.Id);
    }

    public override string ToString() => $"{Kind}/{Id}";
}

/// <summary>Common record kind names. The catalogue intentionally mirrors Motty's record kinds.</summary>
public static class RecordKinds
{
    public const string Setting = "setting";
    public const string DeviceSetting = "device-setting";
    public const string Host = "host";
    public const string Snippet = "snippet";
    public const string Note = "note";
    public const string NoteFolder = "note-folder";
    public const string NoteRevision = "note-revision";
    public const string Highlight = "highlight";
    public const string Trigger = "trigger";
    public const string AiProvider = "ai-provider";
    public const string AutofillRule = "autofill";
    public const string Identity = "identity";
    public const string Forward = "forward";
    public const string WorkspaceTemplate = "workspace-template";
    public const string KnownHost = "known-host";
    public const string JumpRoute = "jump-route";
    public const string ProxyProfile = "proxy-profile";
    public const string KeychainEntry = "keychain-entry";
    public const string FileBookmark = "file-bookmark";
}

/// <summary>The live version of a record that a caller wants written.</summary>
public sealed record RecordEntry
{
    public required string Kind { get; init; }
    public required string Id { get; init; }
    public required byte[] Payload { get; init; }

    public RecordKey Key => new(Kind, Id);
}

/// <summary>A record as it travels between devices: live, or a tombstone.</summary>
public sealed record Record
{
    public required string Kind { get; init; }
    public required string Id { get; init; }
    public required Stamp Stamp { get; init; }
    public bool Deleted { get; init; }
    public byte[]? Payload { get; init; }

    public RecordKey Key => new(Kind, Id);
}

/// <summary>A field-level patch: only the difference between Before and After is applied to the latest value.</summary>
public sealed record PatchEntry
{
    public required string Kind { get; init; }
    public required string Id { get; init; }
    public required JsonChange Change { get; init; }

    public RecordKey Key => new(Kind, Id);
}

/// <summary>
/// JSON object diff input. Objects are patched recursively; arrays are atomic
/// values, so editing one requires having read all of its elements without loss.
/// </summary>
public readonly record struct JsonChange(byte[] Before, byte[] After);

/// <summary>What the application wants stored: differences only.</summary>
public sealed class Change
{
    /// <summary>Diagnostic writer identity; stored in meta("writer").</summary>
    public string? Writer { get; set; }
    public List<RecordEntry> Put { get; } = [];
    public List<RecordKey> Delete { get; } = [];
    public List<PatchEntry> Patch { get; } = [];

    /// <summary>
    /// Guards replacements and deletions against concurrent edits. A null
    /// expected payload requires the record to be absent or deleted.
    /// </summary>
    public Dictionary<RecordKey, byte[]?> Expected { get; } = [];

    /// <summary>Guards the complete live membership and payloads of a kind.</summary>
    public Dictionary<string, List<RecordEntry>> ExpectedKinds { get; } = [];

    /// <summary>Sets values of this device; empty bytes remove the key.</summary>
    public Dictionary<string, byte[]> Local { get; } = [];
    public Dictionary<string, JsonChange> LocalPatch { get; } = [];
    public Dictionary<string, byte[]?> ExpectedLocal { get; } = [];
    public Dictionary<string, Func<byte[], byte[], byte[]>> MergeLocal { get; } = [];
}

/// <summary>Per-device values returned with the live records.</summary>
public sealed record StoreLoadResult(IReadOnlyList<Record> Records, IReadOnlyDictionary<string, byte[]> Local);

/// <summary>What a merge did.</summary>
public sealed record MergeResult(IReadOnlyList<Record> Applied, int Refused);

/// <summary>Error raised when a guarded write would discard data it did not read.</summary>
public sealed class ConfigConflictException : Exception
{
    public ConfigConflictException(string message) : base(message) { }
}

/// <summary>Error raised for invalid record names, payloads or arguments.</summary>
public sealed class ConfigStoreException : Exception
{
    public ConfigStoreException(string message) : base(message) { }
}

/// <summary>Stored schema is newer than this build understands.</summary>
public sealed class ConfigTooNewException : Exception
{
    public ConfigTooNewException(string message) : base(message) { }
}

/// <summary>Boundary limits shared by stores.</summary>
public static class ConfigLimits
{
    public const int MaxPayload = 1 << 20;
    public const int MaxNameBytes = 256;
    public static readonly TimeSpan TombstoneRetention = TimeSpan.FromDays(90);

    public static bool ValidName(string? name) =>
        !string.IsNullOrEmpty(name) &&
        System.Text.Encoding.UTF8.GetByteCount(name) <= MaxNameBytes &&
        !name.Contains('\0');

    public static bool IsValidJson(byte[]? payload)
    {
        if (payload is null) return false;
        try
        {
            using var _ = JsonDocument.Parse(payload);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
