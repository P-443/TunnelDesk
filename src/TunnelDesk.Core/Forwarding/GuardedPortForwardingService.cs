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
    Action<TunnelLogEntry>? Log = null);

/// <summary>
/// Standard SSH port forwarding with a self-loop guard and byte counters.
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
        if (request.Request.ChannelType == DirectTcpIp)
        {
            var forward = request.Request.ConvertTo<PortForwardChannelOpenMessage>();
            int port = (int)forward.Port;
            string target = $"{forward.Host}:{port}";
            if (port == UdpGatewayService.DefaultPort && IsLoopbackHost(forward.Host))
            {
                _config.Log?.Invoke(TunnelLogEntry.Create(TunnelLogSeverity.Info,
                    $"direct-tcpip to {target} routed to the embedded UDP gateway."));
            }
            else
            {
                _config.Log?.Invoke(TunnelLogEntry.Create(TunnelLogSeverity.Debug,
                    $"direct-tcpip to {target} via automatic outbound interface."));
            }

            var decision = await _config.LoopGuard
                .CheckAsync(forward.Host, (int)forward.Port, cancellation)
                .ConfigureAwait(false);
            if (!decision.Allowed)
            {
                request.FailureReason = SshChannelOpenFailureReason.AdministrativelyProhibited;
                request.FailureDescription = decision.Reason;
                _config.Log?.Invoke(TunnelLogEntry.Create(TunnelLogSeverity.Warning, decision.Reason));
                return;
            }
        }

        await base.OnChannelOpeningAsync(request, cancellation).ConfigureAwait(false);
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
            catch (Exception ex) when (IsStreamClosed(ex)) { }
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
            catch (Exception ex) when (IsStreamClosed(ex)) { }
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
            catch (Exception ex) when (IsStreamClosed(ex)) { }
        }

        private static bool IsStreamClosed(Exception ex)
            => ex is ObjectDisposedException or IOException or SocketException;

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
