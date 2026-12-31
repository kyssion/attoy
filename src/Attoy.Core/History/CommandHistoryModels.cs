using System.Text.Json;
using Attoy.Core.Json;
using Attoy.Core.I18n;

namespace Attoy.Core.History;

public sealed record CommandHistoryEntry(string Command, DateTimeOffset Timestamp, string Source);

/// <summary>Local-only bounded command history (never synced or included in backups).</summary>
public sealed class CommandHistoryStore
{
    private readonly object _sync = new();
    private readonly string _path;
    private readonly int _maxEntries;
    private List<CommandHistoryEntry>? _cache;

    public CommandHistoryStore(string path, int maxEntries = 5000)
    {
        _path = Path.GetFullPath(path);
        _maxEntries = Math.Max(100, maxEntries);
    }

    public void Add(string? command, string? source = null)
    {
        var text = (command ?? string.Empty).Replace("\r", "").Replace("\n", " ").Trim();
        if (text.Length == 0 || text.Length > 4000) return;
        lock (_sync)
        {
            var entries = LoadCore();
            if (entries.Count > 0 && entries[0].Command == text && entries[0].Source == (source ?? string.Empty))
                return;
            entries.RemoveAll(e => e.Command == text && e.Source == (source ?? string.Empty));
            entries.Insert(0, new CommandHistoryEntry(text, DateTimeOffset.UtcNow, source ?? string.Empty));
            if (entries.Count > _maxEntries) entries.RemoveRange(_maxEntries, entries.Count - _maxEntries);
            SaveCore(entries);
        }
    }

    public IReadOnlyList<CommandHistoryEntry> Search(string? query = null, int limit = 200)
    {
        var q = (query ?? string.Empty).Trim();
        lock (_sync)
        {
            var entries = LoadCore();
            IEnumerable<CommandHistoryEntry> result = entries;
            if (q.Length > 0)
                result = result.Where(e => e.Command.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                                           e.Source.Contains(q, StringComparison.OrdinalIgnoreCase));
            return result.Take(Math.Clamp(limit, 1, 5000)).ToList();
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            _cache = [];
            try { if (File.Exists(_path)) File.Delete(_path); } catch (IOException) { }
        }
    }

    public int Count
    {
        get { lock (_sync) return LoadCore().Count; }
    }

    private List<CommandHistoryEntry> LoadCore()
    {
        if (_cache is not null) return _cache;
        try
        {
            if (!File.Exists(_path)) return _cache = [];
            var entries = JsonSerializer.Deserialize<List<CommandHistoryEntry>>(File.ReadAllText(_path), AttoyJson.Options) ?? [];
            entries.Sort((a, b) => b.Timestamp.CompareTo(a.Timestamp));
            return _cache = entries;
        }
        catch (Exception)
        {
            return _cache = [];
        }
    }

    private void SaveCore(List<CommandHistoryEntry> entries)
    {
        try
        {
            var dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var temp = _path + ".tmp-" + Guid.NewGuid().ToString("N");
            File.WriteAllText(temp, JsonSerializer.Serialize(entries, AttoyJson.Options));
            File.Move(temp, _path, overwrite: true);
            if (!OperatingSystem.IsWindows())
            {
                try { File.SetUnixFileMode(_path, UnixFileMode.UserRead | UnixFileMode.UserWrite); } catch (Exception) { }
            }
        }
        catch (Exception) { /* history is best-effort */ }
    }
}

public sealed record CompletionCandidate(string Text, string Source, string Suffix);

/// <summary>Completion over a built-in command library plus local history (prefix match on the current line).</summary>
public static class CommandCompletionService
{
    private static readonly string[] BuiltIn =
    [
        "cd ", "ls -la", "pwd", "echo ", "cat ", "tail -f ", "grep -rn ", "find . -name ", "tar -xzvf ", "tar -czvf ",
        "chmod +x ", "chown ", "ps aux", "top", "htop", "df -h", "du -sh ", "free -h", "uname -a", "whoami", "history",
        "ssh ", "scp ", "rsync -avz ", "curl -I ", "wget ", "nc -zv ", "netstat -tulpn", "ss -tulpn",
        "git status", "git log --oneline -10", "git diff", "git add .", "git commit -m ", "git checkout ", "git checkout -b ",
        "git pull --rebase", "git push", "git branch -a", "git stash", "git stash pop", "git fetch --prune",
        "docker ps", "docker ps -a", "docker logs -f ", "docker exec -it ", "docker compose up -d", "docker compose down",
        "docker compose logs -f", "docker images", "docker pull ", "docker build -t ", "docker system df",
        "kubectl get pods", "kubectl get pods -A", "kubectl get svc", "kubectl describe ", "kubectl logs -f ",
        "kubectl apply -f ", "kubectl delete ", "kubectl exec -it ",
        "systemctl status ", "systemctl restart ", "systemctl stop ", "systemctl start ", "journalctl -u ", "journalctl -f",
        "sudo ", "apt update", "apt install ", "yum install ", "dnf install ", "pip install ", "npm install", "cargo build",
        "make", "make install", "pytest", "python3 ", "node ", "go test ./...", "dotnet build", "dotnet test",
    ];

    public static IReadOnlyList<CompletionCandidate> Suggest(string? inputLine, IEnumerable<string>? history = null, int limit = 12)
    {
        var line = LastLine(inputLine ?? string.Empty);
        if (line.Length == 0) return [];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<CompletionCandidate>();
        void Consider(string? candidate, string source)
        {
            var text = candidate ?? string.Empty;
            if (text.Trim().Length == 0 || text.Length <= line.Length || !text.StartsWith(line, StringComparison.Ordinal)) return;
            if (!seen.Add(text)) return;
            result.Add(new CompletionCandidate(text, source, text[line.Length..]));
        }
        if (history is not null)
            foreach (var item in history) Consider(item, Localization.TCurrent("i18n.core.history.source_history"));
        foreach (var item in BuiltIn) Consider(item, Localization.TCurrent("i18n.core.history.source_builtin"));
        result.Sort((a, b) => a.Text.Length.CompareTo(b.Text.Length));
        return result.Take(Math.Clamp(limit, 1, 50)).ToList();
    }

    public static string LastLine(string text)
    {
        var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        var index = normalized.LastIndexOf('\n');
        return index < 0 ? normalized : normalized[(index + 1)..];
    }
}

public static class CommandHistoryPaging
{
    public const int DefaultPageSize = 100;

    public static (IReadOnlyList<T> Items, int Total, int Page, int PageCount) Slice<T>(IReadOnlyList<T> source, int page, int pageSize = DefaultPageSize)
    {
        pageSize = Math.Max(1, pageSize);
        var total = source?.Count ?? 0;
        var pageCount = total == 0 ? 1 : (total + pageSize - 1) / pageSize;
        var normalized = Math.Clamp(page, 0, pageCount - 1);
        if (source is null || total == 0) return ([], 0, 0, 1);
        var skip = normalized * pageSize;
        return (source.Skip(skip).Take(pageSize).ToList(), total, normalized, pageCount);
    }
}
