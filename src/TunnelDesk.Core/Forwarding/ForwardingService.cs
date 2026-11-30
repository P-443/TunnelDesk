using System.Net;
using System.Net.Sockets;
using TunnelDesk.Core.Logging;

namespace TunnelDesk.Core.Forwarding;

public sealed class ForwardingService
{
    private readonly TunnelMetrics _metrics;
    private readonly LoopGuard _loopGuard;
    private readonly Action<TunnelLogEntry>? _log;

    public ForwardingService(TunnelMetrics metrics, LoopGuard loopGuard, Action<TunnelLogEntry>? log = null)
    {
        _metrics = metrics;
        _loopGuard = loopGuard;
        _log = log;
    }

    public async Task OpenDirectAsync(Stream clientStream, string targetHost, int targetPort, CancellationToken cancellationToken = default)
    {
        var decision = await _loopGuard.CheckAsync(targetHost, targetPort, cancellationToken).ConfigureAwait(false);
        if (!decision.Allowed) throw new InvalidOperationException(decision.Reason);

        using var target = new TcpClient();
        await target.ConnectAsync(targetHost, targetPort, cancellationToken).ConfigureAwait(false);
        await using NetworkStream targetStream = target.GetStream();
        var pump = new DuplexStreamPump(_metrics, _log);
        await pump.RunAsync(
            clientStream,
            targetStream,
            halfCloseLeftWrite: () => ValueTask.CompletedTask,
            halfCloseRightWrite: () => { TryShutdown(target.Client, SocketShutdown.Send); return ValueTask.CompletedTask; },
            cancellationToken).ConfigureAwait(false);
    }

    internal async Task PumpTcpPairAsync(TcpClient inbound, TcpClient outbound, CancellationToken cancellationToken)
    {
        await using NetworkStream left = inbound.GetStream();
        await using NetworkStream right = outbound.GetStream();
        var pump = new DuplexStreamPump(_metrics, _log);
        await pump.RunAsync(left, right,
            halfCloseLeftWrite: () => { TryShutdown(inbound.Client, SocketShutdown.Send); return ValueTask.CompletedTask; },
            halfCloseRightWrite: () => { TryShutdown(outbound.Client, SocketShutdown.Send); return ValueTask.CompletedTask; },
            cancellationToken).ConfigureAwait(false);
    }

    private static void TryShutdown(Socket socket, SocketShutdown how)
    {
        try { if (socket.Connected) socket.Shutdown(how); } catch (SocketException) { } catch (ObjectDisposedException) { }
    }
}
