using Attoy.Core.I18n;

namespace Attoy.Sync;

public sealed class SyncBusyException : Exception
{
    public SyncBusyException(string message) : base(message) { }
}

/// <summary>
/// Process-wide and cross-process exclusive lock for one sync operation.
/// Uses an exclusively opened lock file; the OS releases it if the process exits.
/// </summary>
public sealed class SyncLock : IDisposable
{
    private readonly FileStream _stream;
    private readonly string _path;
    private bool _disposed;

    private SyncLock(FileStream stream, string path)
    {
        _stream = stream;
        _path = path;
    }

    public static SyncLock TryAcquire(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("lock path is required", nameof(path));
        var full = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        try
        {
            var stream = new FileStream(full, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.None);
            stream.SetLength(0);
            var marker = System.Text.Encoding.UTF8.GetBytes(Environment.ProcessId + "\n");
            stream.Write(marker);
            stream.Flush();
            return new SyncLock(stream, full);
        }
        catch (IOException ex)
        {
            throw new SyncBusyException(Localization.FormatCurrent("i18n.sync.busy_other_operation", ex.Message));
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new SyncBusyException(Localization.FormatCurrent("i18n.sync.lock_create_failed", ex.Message));
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _stream.Dispose(); } catch (Exception) { }
        try { if (File.Exists(_path)) File.Delete(_path); } catch (Exception) { }
    }
}

public enum SyncFailureKind
{
    Unknown,
    Network,
    Auth,
    Conflict,
    Format,
    RateLimit,
    Busy,
}

/// <summary>Maps sync exceptions/messages to stable failure categories for UI and retry rules.</summary>
public static class SyncFailureClassifier
{
    public static SyncFailureKind Classify(Exception exception)
    {
        if (exception is SyncBusyException) return SyncFailureKind.Busy;
        if (exception is HttpRequestException or TaskCanceledException or TimeoutException or IOException)
            return SyncFailureKind.Network;
        if (exception is BackupException or System.Text.Json.JsonException or FormatException)
            return SyncFailureKind.Format;
        return Classify(exception.Message);
    }

    public static SyncFailureKind Classify(string? message)
    {
        var text = message ?? string.Empty;
        if (text.Contains("正在同步", StringComparison.OrdinalIgnoreCase) || text.Contains("同步锁", StringComparison.OrdinalIgnoreCase))
            return SyncFailureKind.Busy;
        if (text.Contains("401", StringComparison.Ordinal) || text.Contains("403", StringComparison.Ordinal) ||
            text.Contains("认证失败", StringComparison.OrdinalIgnoreCase) || text.Contains("token", StringComparison.OrdinalIgnoreCase) && text.Contains("无效", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("unauthorized", StringComparison.OrdinalIgnoreCase))
            return SyncFailureKind.Auth;
        if (text.Contains("429", StringComparison.Ordinal) || text.Contains("限流", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("rate limit", StringComparison.OrdinalIgnoreCase))
            return SyncFailureKind.RateLimit;
        if (text.Contains("409", StringComparison.Ordinal) || text.Contains("412", StringComparison.Ordinal) ||
            text.Contains("冲突", StringComparison.OrdinalIgnoreCase) || text.Contains("conflict", StringComparison.OrdinalIgnoreCase))
            return SyncFailureKind.Conflict;
        if (text.Contains("密码错误", StringComparison.OrdinalIgnoreCase) || text.Contains("格式", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("损坏", StringComparison.OrdinalIgnoreCase) || text.Contains("JSON", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("备份版本", StringComparison.OrdinalIgnoreCase))
            return SyncFailureKind.Format;
        if (text.Contains("网络", StringComparison.OrdinalIgnoreCase) || text.Contains("超时", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("timeout", StringComparison.OrdinalIgnoreCase) || text.Contains("connection", StringComparison.OrdinalIgnoreCase))
            return SyncFailureKind.Network;
        return SyncFailureKind.Unknown;
    }

    public static string Describe(SyncFailureKind kind) => kind switch
    {
        SyncFailureKind.Busy => Localization.TCurrent("i18n.sync.failure.busy"),
        SyncFailureKind.Network => Localization.TCurrent("i18n.sync.failure.network"),
        SyncFailureKind.Auth => Localization.TCurrent("i18n.sync.failure.auth"),
        SyncFailureKind.Conflict => Localization.TCurrent("i18n.sync.failure.conflict"),
        SyncFailureKind.Format => Localization.TCurrent("i18n.sync.failure.format"),
        SyncFailureKind.RateLimit => Localization.TCurrent("i18n.sync.failure.rate_limit"),
        _ => Localization.TCurrent("i18n.sync.failure.unknown"),
    };
}
