using System.Security.Cryptography;
using System.Text.Json;
using Attoy.Ai;
using Attoy.Core.Json;

namespace Attoy.App.Services;

public sealed record AiStoredMessage(string Role, string Content, bool IsUser, string? AttachmentsLabel = null, string? Reasoning = null);

/// <summary>One saved AI conversation (local only; never synced or included in backups).</summary>
public sealed record AiConversation(
    string Id,
    string Title,
    string Mode,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<AiStoredMessage> Display,
    IReadOnlyList<AiChatMessage> AskHistory,
    IReadOnlyList<AiChatMessage> AgentHistory);

/// <summary>Bounded local JSON store for AI assistant conversations (default 100, atomic writes).</summary>
public sealed class AiConversationStore
{
    public const int DefaultMaxConversations = 100;
    private readonly string _path;
    private readonly int _maxConversations;
    private readonly object _sync = new();

    public AiConversationStore(string path, int maxConversations = DefaultMaxConversations)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("conversation path is required", nameof(path));
        _path = Path.GetFullPath(path);
        _maxConversations = Math.Max(1, maxConversations);
    }

    public string FilePath => _path;
    public static string NewId() => "conv_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();

    public IReadOnlyList<AiConversation> Load()
    {
        lock (_sync)
        {
            var list = ReadLocked();
            list.Sort((a, b) => b.UpdatedAt.CompareTo(a.UpdatedAt));
            return list;
        }
    }

    public AiConversation? Get(string id)
    {
        lock (_sync) return ReadLocked().FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.Ordinal));
    }

    public void Save(AiConversation conversation)
    {
        ArgumentNullException.ThrowIfNull(conversation);
        if (string.IsNullOrWhiteSpace(conversation.Id)) throw new ArgumentException("conversation id is required", nameof(conversation));
        lock (_sync)
        {
            var list = ReadLocked();
            var index = list.FindIndex(c => string.Equals(c.Id, conversation.Id, StringComparison.Ordinal));
            if (index >= 0) list[index] = conversation;
            else list.Add(conversation);
            list.Sort((a, b) => b.UpdatedAt.CompareTo(a.UpdatedAt));
            if (list.Count > _maxConversations) list = list.Take(_maxConversations).ToList();
            WriteLocked(list);
        }
    }

    public bool Delete(string id)
    {
        lock (_sync)
        {
            var list = ReadLocked();
            var removed = list.RemoveAll(c => string.Equals(c.Id, id, StringComparison.Ordinal)) > 0;
            if (removed) WriteLocked(list);
            return removed;
        }
    }

    private List<AiConversation> ReadLocked()
    {
        if (!File.Exists(_path)) return [];
        try
        {
            var bytes = File.ReadAllBytes(_path);
            if (bytes.Length == 0) return [];
            var list = JsonSerializer.Deserialize<List<AiConversation>>(bytes, AttoyJson.Options);
            return list?.Where(c => c is not null && !string.IsNullOrWhiteSpace(c.Id)).ToList() ?? [];
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private void WriteLocked(List<AiConversation> list)
    {
        var dir = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(list, AttoyJson.Options);
        var temp = _path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(temp, bytes);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.Move(temp, _path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}
