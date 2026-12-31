using Attoy.Core.I18n;

namespace Attoy.Remote;

/// <summary>Result or failure kind for one line of the bounded monitor protocol.</summary>
public class RemoteStatsException : Exception
{
    public RemoteStatsException(string message, Exception? inner = null) : base(message, inner) { }
}

public sealed class RemoteStatsUnsupportedException : RemoteStatsException
{
    public RemoteStatsUnsupportedException(string platform)
        : base(Localization.FormatCurrent("i18n.remote.stats_unsupported_platform", platform)) => Platform = platform;
    public string Platform { get; }
}

public sealed class RemoteStatsTimeoutException : RemoteStatsException
{
    public RemoteStatsTimeoutException(string message) : base(message) { }
}
