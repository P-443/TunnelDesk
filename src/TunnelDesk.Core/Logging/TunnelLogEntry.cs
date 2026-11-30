namespace TunnelDesk.Core.Logging;

public enum TunnelLogSeverity
{
    Debug,
    Info,
    Warning,
    Error
}

public sealed record TunnelLogEntry(DateTimeOffset Timestamp, TunnelLogSeverity Severity, string Message, string? Detail = null)
{
    public static TunnelLogEntry Create(TunnelLogSeverity severity, string message, string? detail = null)
        => new(DateTimeOffset.UtcNow, severity, message, detail);
}
