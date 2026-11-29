using System.Threading;

namespace TunnelDesk.Core.Diagnostics;

public sealed class TunnelMetrics
{
    private long _activeConnections;
    private long _activeChannels;
    private long _bytesFromClient;
    private long _bytesToClient;

    public long ActiveConnections => Interlocked.Read(ref _activeConnections);
    public long ActiveChannels => Interlocked.Read(ref _activeChannels);
    public long BytesFromClient => Interlocked.Read(ref _bytesFromClient);
    public long BytesToClient => Interlocked.Read(ref _bytesToClient);

    public IDisposable TrackConnection()
    {
        Interlocked.Increment(ref _activeConnections);
        return new CounterScope(() => Interlocked.Decrement(ref _activeConnections));
    }

    public IDisposable TrackChannel()
    {
        Interlocked.Increment(ref _activeChannels);
        return new CounterScope(() => Interlocked.Decrement(ref _activeChannels));
    }

    public void AddFromClient(long byteCount) => Interlocked.Add(ref _bytesFromClient, byteCount);
    public void AddToClient(long byteCount) => Interlocked.Add(ref _bytesToClient, byteCount);

    private sealed class CounterScope(Action dispose) : IDisposable
    {
        private Action? _dispose = dispose;

        public void Dispose() => Interlocked.Exchange(ref _dispose, null)?.Invoke();
    }
}
