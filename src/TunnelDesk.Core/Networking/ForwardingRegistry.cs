using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using TunnelDesk.Core.Diagnostics;

namespace TunnelDesk.Core.Networking;

public sealed class ForwardingRegistry : IAsyncDisposable
{
    private readonly ConcurrentDictionary<int, ForwardListener> _listeners = new();
    private readonly TunnelLog _log;

    public ForwardingRegistry(TunnelLog log)
    {
        _log = log;
    }

    public IReadOnlyCollection<IPEndPoint> ActiveEndpoints =>
        _listeners.Values.Select(item => (IPEndPoint)item.Listener.LocalEndpoint).ToArray();

    public async Task<int> StartListenerAsync(
        IPAddress bindAddress,
        int requestedPort,
        Func<TcpClient, CancellationToken, Task> accepted,
        CancellationToken cancellationToken)
    {
        var listener = new TcpListener(bindAddress, requestedPort);
        listener.Start();
        var actualPort = ((IPEndPoint)listener.LocalEndpoint).Port;
        var forward = new ForwardListener(listener, new CancellationTokenSource(), accepted);
        if (!_listeners.TryAdd(actualPort, forward))
        {
            listener.Stop();
            forward.Cancellation.Dispose();
            throw new InvalidOperationException($"A listener for port {actualPort} already exists.");
        }

        _log.Info("remote-forward", $"Remote forwarding listener started on {bindAddress}:{actualPort}.");
        _ = Task.Run(() => AcceptLoopAsync(actualPort, forward));
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        return actualPort;
    }

    public bool StopListener(int port)
    {
        if (!_listeners.TryRemove(port, out var forward))
        {
            return false;
        }

        forward.Cancellation.Cancel();
        forward.Listener.Stop();
        forward.Cancellation.Dispose();
        _log.Info("remote-forward", $"Remote forwarding listener on port {port} stopped.");
        return true;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var port in _listeners.Keys)
        {
            StopListener(port);
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }

    private async Task AcceptLoopAsync(int port, ForwardListener forward)
    {
        while (!forward.Cancellation.IsCancellationRequested)
        {
            try
            {
                var client = await forward.Listener.AcceptTcpClientAsync(forward.Cancellation.Token).ConfigureAwait(false);
                _ = Task.Run(() => forward.Accepted(client, forward.Cancellation.Token));
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (Exception ex)
            {
                _log.Warning("remote-forward", $"Listener {port} accept failed: {ex.Message}");
            }
        }
    }

    private sealed record ForwardListener(
        TcpListener Listener,
        CancellationTokenSource Cancellation,
        Func<TcpClient, CancellationToken, Task> Accepted);
}
