namespace Attoy.Core.Logging;

public sealed record SessionLogEntry
{
    public string Id { get; init; } = string.Empty;
    public string Kind { get; init; } = "local";
    public string? HostId { get; init; }
    public string Label { get; init; } = string.Empty;
    public string? Address { get; init; }
    public string? User { get; init; }
    public string Protocol { get; init; } = string.Empty;
    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset? EndedAt { get; init; }
    public long DurationMs { get; init; }
    public string? CloseReason { get; init; }
    public int InputCount { get; init; }
}

public sealed record SessionLogInput
{
    public string SessionId { get; init; } = string.Empty;
    public DateTimeOffset Timestamp { get; init; }
    public string Text { get; init; } = string.Empty;
}
