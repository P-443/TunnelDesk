using System.Net;
using System.Net.Sockets;
using TunnelDesk.Core.Logging;

namespace TunnelDesk.Core.Forwarding;

public sealed class ForwardListener : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly Func<CancellationToken, Task<TcpClient>> _connectOutbound;
    private readonly ForwardingService _forwarding;
    private readonly Action<TunnelLogEntry>? _log;
    private readonly CancellationTokenSource _cts = new();
    private readonly List<Task> _connections = [];
    private Task? _acceptLoop;
    private int _disposed;

    public IPEndPoint EndPoint => (IPEndPoint)_listener.LocalEndpoint;

    public ForwardListener(IPAddress address, int port, Func<CancellationToken, Task<TcpClient>> connectOutbound, ForwardingService forwarding, Action<TunnelLogEntry>? log = null)
    {
        _listener = new TcpListener(address, port);
        _connectOutbound = connectOutbound;
        _forwarding = forwarding;
        _log = log;
    }

    public void Start()
    {
        _listener.Start();
        _acceptLoop = AcceptLoopAsync(_cts.Token);
        _log?.Invoke(TunnelLogEntry.Create(TunnelLogSeverity.Info, $"Remote forward listening on {EndPoint}."));
    }

    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var inbound = await _listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
                var task = HandleAsync(inbound, cancellationToken);
                lock (_connections) _connections.Add(task);
                _ = task.ContinueWith(t => { lock (_connections) _connections.Remove(t); }, TaskScheduler.Default);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (ObjectDisposedException) { }
    }

    private async Task HandleAsync(TcpClient inbound, CancellationToken cancellationToken)
    {
        using (inbound)
        using (var outbound = await _connectOutbound(cancellationToken).ConfigureAwait(false))
        {
            await _forwarding.PumpTcpPairAsync(inbound, outbound, cancellationToken).ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _cts.Cancel();
        _listener.Stop();
        if (_acceptLoop is not null)
        {
            try { await _acceptLoop.ConfigureAwait(false); } catch (OperationCanceledException) { }
        }
        Task[] active;
        lock (_connections) active = _connections.ToArray();
        try { await Task.WhenAll(active).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); } catch { }
        _cts.Dispose();
        _log?.Invoke(TunnelLogEntry.Create(TunnelLogSeverity.Info, "Remote forward listener stopped."));
    }
}
