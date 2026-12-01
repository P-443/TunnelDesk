using System.IO;
using System.Net.Sockets;
using Microsoft.DevTunnels.Ssh;
using Microsoft.DevTunnels.Ssh.Events;
using Microsoft.DevTunnels.Ssh.Messages;
using Microsoft.DevTunnels.Ssh.Services;
using Microsoft.DevTunnels.Ssh.Tcp;
using Microsoft.DevTunnels.Ssh.Tcp.Events;
using TunnelDesk.Core.Logging;
using TunnelDesk.Core.Networking;

namespace TunnelDesk.Core.Forwarding;

public sealed record PortForwardingGuardConfig(
    LoopGuard LoopGuard,
    TunnelMetrics Metrics,
    Action<TunnelLogEntry>? Log = null,
    OutboundConnector? Connector = null);

/// <summary>
/// Standard SSH port forwarding with a self-loop guard, interface-bound outbound connects
/// and byte counters.
/// </summary>
[ServiceActivation(SessionRequest = "tcpip-forward")]
[ServiceActivation(SessionRequest = "cancel-tcpip-forward")]
[ServiceActivation(ChannelType = "forwarded-tcpip")]
[ServiceActivation(ChannelType = "direct-tcpip")]
public sealed class GuardedPortForwardingService : PortForwardingService
{
    private const string DirectTcpIp = "direct-tcpip";
    private readonly PortForwardingGuardConfig _config;

    public GuardedPortForwardingService(SshSession session, PortForwardingGuardConfig config)
        : base(session)
    {
        _config = config;
        ForwardedPortConnecting += OnForwardedPortConnecting;
    }

    protected override async Task OnChannelOpeningAsync(
        SshChannelOpeningEventArgs request,
        CancellationToken cancellation)
    {
        if (request.Request.ChannelType != DirectTcpIp)
        {
            await base.OnChannelOpeningAsync(request, cancellation).ConfigureAwait(false);
            return;
        }

        var forward = request.Request.ConvertTo<PortForwardChannelOpenMessage>();
        int port = (int)forward.Port;
        string host = forward.Host;
        string target = $"{host}:{port}";
        bool loopback = IsLoopbackHost(host);

        if (port == UdpGatewayService.DefaultPort && loopback)
        {
            _config.Log?.Invoke(TunnelLogEntry.Create(TunnelLogSeverity.Info,
                $"direct-tcpip to {target} routed to the embedded UDP gateway."));
        }
        else
        {
            _config.Log?.Invoke(TunnelLogEntry.Create(TunnelLogSeverity.Debug,
                $"direct-tcpip to {target} requested."));
        }

        var decision = await _config.LoopGuard
            .CheckAsync(host, port, cancellation)
            .ConfigureAwait(false);
        if (!decision.Allowed)
        {
            request.FailureReason = SshChannelOpenFailureReason.AdministrativelyProhibited;
            request.FailureDescription = decision.Reason;
            _config.Log?.Invoke(TunnelLogEntry.Create(TunnelLogSeverity.Warning, decision.Reason));
            return;
        }

        // Loopback targets (including the embedded UDP gateway) keep the library's local
        // connect path. Everything else is dialed by TunnelDesk so DNS and the local
        // interface stay independent of any VPN client running on this machine.
        if (loopback || _config.Connector is null || !request.IsRemoteRequest)
        {
            await base.OnChannelOpeningAsync(request, cancellation).ConfigureAwait(false);
            return;
        }

        var channelStream = new SshStream(request.Channel);
        try
        {
            OutboundConnection connection = await _config.Connector
                .ConnectAsync(host, port, cancellation)
                .ConfigureAwait(false);

            _config.Log?.Invoke(TunnelLogEntry.Create(TunnelLogSeverity.Info,
                $"direct-tcpip {target} connected as {connection.RemoteEndPoint} " +
                $"from {connection.LocalEndPoint}."));
            _ = PumpAsync(channelStream, connection, target);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            await channelStream.DisposeAsync().ConfigureAwait(false);
            throw;
        }
        catch (Exception ex)
        {
            await channelStream.DisposeAsync().ConfigureAwait(false);
            request.FailureReason = SshChannelOpenFailureReason.ConnectFailed;
            request.FailureDescription = ex.Message;
            string nic = _config.Connector?.Interface.Description ?? "automatic";
            _config.Log?.Invoke(TunnelLogEntry.Create(TunnelLogSeverity.Warning,
                $"direct-tcpip {target} failed on {nic}.",
                SummarizeException(ex)));
        }
    }

    private async Task PumpAsync(
        SshStream channelStream,
        OutboundConnection connection,
        string target)
    {
        using (connection)
        using (_config.Metrics.TrackTunnel())
        using (var cts = new CancellationTokenSource())
        {
            NetworkStream tcp = connection.Client.GetStream();
            long sent = 0;
            long received = 0;

            Task up = CopyAsync(channelStream, tcp, count =>
            {
                sent += count;
                _config.Metrics.AddSent(count);
            }, cts.Token);

            Task down = CopyAsync(tcp, channelStream, count =>
            {
                received += count;
                _config.Metrics.AddReceived(count);
            }, cts.Token);

            string firstClose = "unknown";
            try
            {
                Task first = await Task.WhenAny(up, down).ConfigureAwait(false);
                firstClose = ReferenceEquals(first, up) ? "client" : "remote";
                cts.Cancel();
                await Task.WhenAll(up, down).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _config.Log?.Invoke(TunnelLogEntry.Create(TunnelLogSeverity.Debug,
                    $"direct-tcpip {target} ended.", ex.Message));
            }
            finally
            {
                // DisposeAsync observes the SSH channel close task; fire-and-forget Dispose
                // produced unobserved AggregateExceptions when the peer had already left.
                await channelStream.DisposeAsync().ConfigureAwait(false);
                _config.Log?.Invoke(TunnelLogEntry.Create(TunnelLogSeverity.Debug,
                    $"direct-tcpip {target} closed; up={sent} down={received}; first close: {firstClose}."));
            }
        }
    }

    private static async Task CopyAsync(
        Stream source, Stream destination, Action<long> record, CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[32 * 1024];
        while (!cancellationToken.IsCancellationRequested)
        {
            int read;
            try
            {
                read = await source.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) when (IsStreamClosed(ex)) { return; }

            if (read == 0) return;

            try
            {
                await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) when (IsStreamClosed(ex)) { return; }

            record(read);
        }
    }

    private static bool IsLoopbackHost(string host)
        => host.Equals("127.0.0.1", StringComparison.Ordinal) ||
           host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
           host.Equals("::1", StringComparison.Ordinal);

    private void OnForwardedPortConnecting(object? sender, ForwardedPortConnectingEventArgs e)
    {
        var lease = _config.Metrics.TrackTunnel();
        e.TransformTask = Task.FromResult<Stream?>(new MeteredStream(e.Stream, _config.Metrics, lease, _config.Log));
    }

    private static bool IsStreamClosed(Exception ex)
    {
        if (ex is AggregateException aggregate)
        {
            return aggregate.Flatten().InnerExceptions.Any(IsStreamClosed);
        }

        if (ex is ObjectDisposedException or OperationCanceledException) return true;
        if (ex is SocketException socket)
        {
            return socket.SocketErrorCode is SocketError.ConnectionReset or SocketError.ConnectionAborted
                or SocketError.Shutdown or SocketError.OperationAborted or SocketError.TimedOut
                or SocketError.NetworkReset or SocketError.NotConnected or SocketError.Interrupted;
        }

        if (ex is SshConnectionException ssh)
        {
            return ssh.DisconnectReason is SshDisconnectReason.ConnectionLost
                or SshDisconnectReason.ByApplication;
        }

        if (ex is IOException io && io.InnerException is SocketException inner)
        {
            return IsStreamClosed(inner);
        }

        return ex.InnerException is not null && IsStreamClosed(ex.InnerException);
    }

    private static string SummarizeException(Exception ex)
    {
        if (ex is SocketException socket)
        {
            return $"SocketError.{socket.SocketErrorCode} ({(int)socket.SocketErrorCode}): {socket.Message}";
        }

        return ex.Message;
    }

    private sealed class MeteredStream : Stream
    {
        private readonly Stream _inner;
        private readonly TunnelMetrics _metrics;
        private readonly IDisposable _lease;
        private readonly Action<TunnelLogEntry>? _log;

        public MeteredStream(Stream inner, TunnelMetrics metrics, IDisposable lease, Action<TunnelLogEntry>? log)
        {
            _inner = inner;
            _metrics = metrics;
            _lease = lease;
            _log = log;
        }

        public override bool CanRead => _inner.CanRead;
        public override bool CanSeek => _inner.CanSeek;
        public override bool CanWrite => _inner.CanWrite;
        public override bool CanTimeout => _inner.CanTimeout;
        public override int ReadTimeout { get => _inner.ReadTimeout; set => _inner.ReadTimeout = value; }
        public override int WriteTimeout { get => _inner.WriteTimeout; set => _inner.WriteTimeout = value; }
        public override long Length => _inner.Length;
        public override long Position { get => _inner.Position; set => _inner.Position = value; }

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            try
            {
                int read = await _inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                _metrics.AddReceived(read);
                return read;
            }
            catch (Exception ex) when (IsStreamClosed(ex)) { return 0; }
        }

        public override async ValueTask WriteAsync(
            ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            try
            {
                await _inner.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
                _metrics.AddSent(buffer.Length);
            }
            catch (Exception ex) when (IsStreamClosed(ex))
            {
                throw new IOException("Forwarded stream closed.", ex);
            }
        }

        public override async Task<int> ReadAsync(
            byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            try
            {
                int read = await _inner.ReadAsync(buffer, offset, count, cancellationToken).ConfigureAwait(false);
                _metrics.AddReceived(read);
                return read;
            }
            catch (Exception ex) when (IsStreamClosed(ex)) { return 0; }
        }

        public override async Task WriteAsync(
            byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            try
            {
                await _inner.WriteAsync(buffer, offset, count, cancellationToken).ConfigureAwait(false);
                _metrics.AddSent(count);
            }
            catch (Exception ex) when (IsStreamClosed(ex))
            {
                throw new IOException("Forwarded stream closed.", ex);
            }
        }

        public override void Flush()
        {
            try { _inner.Flush(); }
            catch (Exception ex) when (IsStreamClosed(ex)) { }
        }

        public override async Task FlushAsync(CancellationToken cancellationToken)
        {
            try { await _inner.FlushAsync(cancellationToken).ConfigureAwait(false); }
            catch (Exception ex) when (IsStreamClosed(ex)) { }
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            try
            {
                int read = _inner.Read(buffer, offset, count);
                _metrics.AddReceived(read);
                return read;
            }
            catch (Exception ex) when (IsStreamClosed(ex)) { return 0; }
        }

        public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);
        public override void SetLength(long value) => _inner.SetLength(value);

        public override void Write(byte[] buffer, int offset, int count)
        {
            try
            {
                _inner.Write(buffer, offset, count);
                _metrics.AddSent(count);
            }
            catch (Exception ex) when (IsStreamClosed(ex))
            {
                throw new IOException("Forwarded stream closed.", ex);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _lease.Dispose();
                _log?.Invoke(TunnelLogEntry.Create(TunnelLogSeverity.Debug, "Forwarded connection closed."));
            }
            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            _lease.Dispose();
            await _inner.DisposeAsync().ConfigureAwait(false);
            GC.SuppressFinalize(this);
        }
    }
}
