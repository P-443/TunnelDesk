using System.Net;
using System.Net.Sockets;
using TunnelDesk.Core.Logging;

namespace TunnelDesk.Core.Networking;

public sealed record OutboundConnection(
    TcpClient Client,
    IPEndPoint RemoteEndPoint,
    IPEndPoint? LocalEndPoint,
    string InterfaceName) : IDisposable
{
    public void Dispose() => Client.Dispose();
}

/// <summary>
/// Opens outbound TCP connections on the detected physical interface. Binding the local
/// address keeps a same-machine VPN client from capturing TunnelDesk's own traffic and
/// sending it back into the SSH listener. Every bound attempt falls back to the normal
/// route table, so unusual network layouts still work.
/// </summary>
public sealed class OutboundConnector
{
    private static readonly TimeSpan BoundTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan DirectTimeout = TimeSpan.FromSeconds(15);

    private readonly OutboundInterface _interface;
    private readonly DnsResolver _resolver;
    private readonly Action<TunnelLogEntry>? _log;
    private long _bindPausedUntil;

    public OutboundConnector(
        OutboundInterface outboundInterface,
        DnsResolver resolver,
        Action<TunnelLogEntry>? log = null)
    {
        _interface = outboundInterface;
        _resolver = resolver;
        _log = log;
    }

    public OutboundInterface Interface => _interface;

    public async Task<OutboundConnection> ConnectAsync(
        string host, int port, CancellationToken cancellationToken = default)
    {
        IPAddress[] addresses = await _resolver.ResolveAsync(host, cancellationToken).ConfigureAwait(false);
        if (addresses.Length == 0)
        {
            throw new IOException($"Could not resolve '{host}'.");
        }

        Exception? lastError = null;
        foreach (IPAddress address in addresses)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return await ConnectAsync(address, port, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex) when (ex is SocketException or IOException or OperationCanceledException)
            {
                lastError = ex;
            }
        }

        throw new IOException(
            $"Could not connect to {host}:{port}. {lastError?.Message}".TrimEnd(), lastError);
    }

    private async Task<OutboundConnection> ConnectAsync(
        IPAddress address, int port, CancellationToken cancellationToken)
    {
        bool loopback = IPAddress.IsLoopback(address);
        IPAddress? local = _interface.LocalAddress;
        bool canPin = !loopback &&
                      (local is not null && local.AddressFamily == address.AddressFamily ||
                       _interface.InterfaceIndex > 0) &&
                      Environment.TickCount64 >= Interlocked.Read(ref _bindPausedUntil);

        if (canPin)
        {
            try
            {
                return await AttemptAsync(address, port, local, _interface.InterfaceIndex,
                        BoundTimeout, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex) when (ex is SocketException or IOException or OperationCanceledException)
            {
                if (ex is SocketException socket &&
                    socket.SocketErrorCode is SocketError.AddressNotAvailable or
                        SocketError.NetworkUnreachable or SocketError.NetworkDown or
                        SocketError.AddressFamilyNotSupported)
                {
                    Interlocked.Exchange(ref _bindPausedUntil, Environment.TickCount64 + 60_000);
                }

                _log?.Invoke(TunnelLogEntry.Create(TunnelLogSeverity.Debug,
                    $"Bound outbound connect to {local} failed for {address}:{port} on {_interface.Description}.",
                    ex.Message));

                // A selected NIC is explicit: never leak this connection into the automatic
                // route, because a local VPN client owns it and the traffic would loop back.
                // Retry once on the selected NIC, then fail just this channel.
                if (!_interface.IsAutomatic)
                {
                    try
                    {
                        return await AttemptAsync(address, port, local, _interface.InterfaceIndex,
                                BoundTimeout, cancellationToken)
                            .ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                    catch (Exception retryEx) when (retryEx is SocketException or IOException or OperationCanceledException)
                    {
                        throw new IOException(
                            $"Could not connect to {address}:{port} on {_interface.Description}. " +
                            $"{Summarize(retryEx)}", retryEx);
                    }
                }
            }
        }

        return await AttemptAsync(address, port, null, 0, DirectTimeout, cancellationToken)
            .ConfigureAwait(false);
    }

    private static string Summarize(Exception ex) => ex is SocketException socket
        ? $"SocketError.{socket.SocketErrorCode}: {socket.Message}"
        : ex.Message;

    private async Task<OutboundConnection> AttemptAsync(
        IPAddress address,
        int port,
        IPAddress? local,
        int interfaceIndex,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout);

        var client = new TcpClient(address.AddressFamily);
        try
        {
            SocketEgress.Pin(client.Client, interfaceIndex);
            if (local is not null && local.AddressFamily == address.AddressFamily)
            {
                client.Client.Bind(new IPEndPoint(local, 0));
            }
            await client.ConnectAsync(address, port, cts.Token).ConfigureAwait(false);
            var remote = (IPEndPoint)client.Client.RemoteEndPoint!;
            _log?.Invoke(TunnelLogEntry.Create(TunnelLogSeverity.Debug,
                $"Outbound TCP {remote} opened from {client.Client.LocalEndPoint} on {_interface.Description}."));
            return new OutboundConnection(
                client, remote, client.Client.LocalEndPoint as IPEndPoint, _interface.Description);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }
}
