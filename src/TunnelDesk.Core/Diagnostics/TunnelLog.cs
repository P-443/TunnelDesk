namespace TunnelDesk.Core.Diagnostics;

public sealed class TunnelLog
{
    private readonly object _gate = new();
    private readonly Queue<TunnelLogEvent> _events = new();

    public TunnelLog(int capacity = 500)
    {
        Capacity = capacity <= 0 ? throw new ArgumentOutOfRangeException(nameof(capacity)) : capacity;
    }

    public int Capacity { get; }

    public event EventHandler<TunnelLogEvent>? EventWritten;

    public IReadOnlyList<TunnelLogEvent> Snapshot()
    {
        lock (_gate)
        {
            return _events.ToArray();
        }
    }

    public void Info(string category, string message, string? connectionId = null, string? tunnelId = null) =>
        Write(TunnelLogSeverity.Info, category, message, connectionId, tunnelId);

    public void Warning(string category, string message, string? connectionId = null, string? tunnelId = null) =>
        Write(TunnelLogSeverity.Warning, category, message, connectionId, tunnelId);

    public void Error(string category, string message, string? connectionId = null, string? tunnelId = null) =>
        Write(TunnelLogSeverity.Error, category, message, connectionId, tunnelId);

    private void Write(TunnelLogSeverity severity, string category, string message, string? connectionId, string? tunnelId)
    {
        var item = new TunnelLogEvent(DateTimeOffset.UtcNow, severity, category, message, connectionId, tunnelId);
        lock (_gate)
        {
            while (_events.Count >= Capacity)
            {
                _events.Dequeue();
            }

            _events.Enqueue(item);
        }

        EventWritten?.Invoke(this, item);
    }
}

public sealed record TunnelLogEvent(
    DateTimeOffset Timestamp,
    TunnelLogSeverity Severity,
    string Category,
    string Message,
    string? ConnectionId,
    string? TunnelId);

public enum TunnelLogSeverity
{
    Info,
    Warning,
    Error
}
