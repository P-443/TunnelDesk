using TunnelDesk.Core.Models;

namespace TunnelDesk.Core.Forwarding;

public sealed class TunnelMetrics
{
    private long _active;
    private long _bytesReceived;
    private long _bytesSent;
    private int _errors;

    public int ActiveTunnelCount => (int)Interlocked.Read(ref _active);
    public long BytesReceived => Interlocked.Read(ref _bytesReceived);
    public long BytesSent => Interlocked.Read(ref _bytesSent);
    public int ErrorCount => Volatile.Read(ref _errors);

    public IDisposable TrackTunnel()
    {
        Interlocked.Increment(ref _active);
        return new Lease(this);
    }

    public void AddReceived(long count) => Interlocked.Add(ref _bytesReceived, count);
    public void AddSent(long count) => Interlocked.Add(ref _bytesSent, count);
    public void AddError() => Interlocked.Increment(ref _errors);

    public TunnelStatusSnapshot Snapshot(bool running, string address, int port, string user, string? lastError = null)
        => new(running, address, port, user, ActiveTunnelCount, BytesReceived, BytesSent, ErrorCount, lastError);

    private sealed class Lease(TunnelMetrics owner) : IDisposable
    {
        private int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0) Interlocked.Decrement(ref owner._active);
        }
    }
}
