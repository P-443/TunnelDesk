using TunnelDesk.Core.Forwarding;

namespace TunnelDesk.Core.Protocol;

public sealed class SshSession : IAsyncDisposable
{
    private readonly List<ForwardListener> _listeners = [];
    private readonly CancellationTokenSource _cts = new();
    private int _disposed;

    public Guid Id { get; } = Guid.NewGuid();

    public void Own(ForwardListener listener) => _listeners.Add(listener);

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _cts.Cancel();
        foreach (var listener in _listeners.ToArray()) await listener.DisposeAsync().ConfigureAwait(false);
        _listeners.Clear();
        _cts.Dispose();
    }
}
