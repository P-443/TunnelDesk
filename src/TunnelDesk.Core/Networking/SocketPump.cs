using System.Net.Sockets;
using TunnelDesk.Core.Diagnostics;

namespace TunnelDesk.Core.Networking;

public static class SocketPump
{
    public static async Task CopyBidirectionalAsync(
        NetworkStream left,
        NetworkStream right,
        TunnelMetrics metrics,
        CancellationToken cancellationToken)
    {
        await Task.WhenAll(
            CopyAsync(left, right, bytes => metrics.AddFromClient(bytes), cancellationToken),
            CopyAsync(right, left, bytes => metrics.AddToClient(bytes), cancellationToken)).ConfigureAwait(false);
    }

    private static async Task CopyAsync(Stream source, Stream destination, Action<int> account, CancellationToken cancellationToken)
    {
        var buffer = new byte[16 * 1024];
        while (!cancellationToken.IsCancellationRequested)
        {
            var read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            account(read);
        }
    }
}
