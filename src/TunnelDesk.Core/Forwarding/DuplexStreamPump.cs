using TunnelDesk.Core.Logging;

namespace TunnelDesk.Core.Forwarding;

public sealed class DuplexStreamPump
{
    private readonly TunnelMetrics _metrics;
    private readonly Action<TunnelLogEntry>? _log;

    public DuplexStreamPump(TunnelMetrics metrics, Action<TunnelLogEntry>? log = null)
    {
        _metrics = metrics;
        _log = log;
    }

    public async Task RunAsync(
        Stream left,
        Stream right,
        Func<ValueTask>? halfCloseLeftWrite = null,
        Func<ValueTask>? halfCloseRightWrite = null,
        CancellationToken cancellationToken = default)
    {
        using var lease = _metrics.TrackTunnel();
        var leftToRight = PumpOneWayAsync(left, right, _metrics.AddSent, halfCloseRightWrite, "client→target", cancellationToken);
        var rightToLeft = PumpOneWayAsync(right, left, _metrics.AddReceived, halfCloseLeftWrite, "target→client", cancellationToken);
        await Task.WhenAll(leftToRight, rightToLeft).ConfigureAwait(false);
    }

    private async Task PumpOneWayAsync(
        Stream source,
        Stream destination,
        Action<long> recordBytes,
        Func<ValueTask>? halfCloseDestinationWrite,
        string direction,
        CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[32 * 1024];
        try
        {
            while (true)
            {
                int read = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken).ConfigureAwait(false);
                if (read == 0) break;
                await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
                recordBytes(read);
            }

            if (halfCloseDestinationWrite is not null) await halfCloseDestinationWrite().ConfigureAwait(false);
            _log?.Invoke(TunnelLogEntry.Create(TunnelLogSeverity.Debug, $"EOF propagated for {direction}."));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (IOException ex) when (IsExpectedSocketClose(ex))
        {
            _log?.Invoke(TunnelLogEntry.Create(TunnelLogSeverity.Debug, $"Stream closed during {direction}.", ex.Message));
        }
        catch (ObjectDisposedException) { }
        catch (Exception ex)
        {
            _metrics.AddError();
            _log?.Invoke(TunnelLogEntry.Create(TunnelLogSeverity.Error, $"Forwarding failed for {direction}.", ex.Message));
            throw;
        }
    }

    private static bool IsExpectedSocketClose(IOException ex) => ex.InnerException is System.Net.Sockets.SocketException;
}
