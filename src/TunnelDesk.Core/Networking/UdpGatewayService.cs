using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using TunnelDesk.Core.Logging;

namespace TunnelDesk.Core.Networking;

public sealed record UdpGatewayStats(
    long Sessions,
    long Connections,
    int ActiveConnections,
    long PacketsUp,
    long PacketsDown,
    long Errors,
    string DnsServer,
    int Port);

/// <summary>
/// badvpn-compatible UDP gateway (PacketProto). NetMod reaches it with SSH
/// <c>direct-tcpip</c> to 127.0.0.1:7300; UDP sockets bind to Any:0 so Windows picks
/// the active internet interface automatically.
/// </summary>
public sealed class UdpGatewayService : IAsyncDisposable
{
    public const int DefaultPort = 7300;
    public const string BindAddress = "127.0.0.1";

    private const byte FlagKeepAlive = 1;
    private const byte FlagRebind = 2;
    private const byte FlagDns = 4;
    private const byte FlagIpv6 = 8;
    private const int MaxConnsPerSession = 256;
    private const int MaxFrameLength = 65536;
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(120);

    private readonly int _port;
    private readonly string _dnsServer;
    private readonly IPEndPoint _dnsEndPoint;
    private readonly OutboundInterface? _outbound;
    private readonly Action<TunnelLogEntry>? _log;
    private readonly ConcurrentDictionary<Session, byte> _sessions = new();
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private long _sessionsTotal;
    private long _connectionsTotal;
    private long _packetsUp;
    private long _packetsDown;
    private long _errors;

    public UdpGatewayService(
        int port = DefaultPort,
        string? dnsServer = null,
        Action<TunnelLogEntry>? log = null,
        OutboundInterface? outbound = null)
    {
        _port = port;
        _dnsServer = string.IsNullOrWhiteSpace(dnsServer)
            ? OutboundRouting.Detect().DnsServer
            : dnsServer!;
        _dnsEndPoint = ParseDnsEndPoint(_dnsServer);
        _log = log;
        _outbound = outbound;
    }

    public int BoundPort { get; private set; }
    public bool IsRunning => _cts is not null && !_cts.IsCancellationRequested;

    public UdpGatewayStats Stats => new(
        Interlocked.Read(ref _sessionsTotal),
        Interlocked.Read(ref _connectionsTotal),
        _sessions.Keys.Sum(s => s.ConnectionCount),
        Interlocked.Read(ref _packetsUp),
        Interlocked.Read(ref _packetsDown),
        Interlocked.Read(ref _errors),
        _dnsServer,
        BoundPort);

    public event EventHandler<TunnelLogEntry>? LogReceived;

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (IsRunning) return Task.CompletedTask;

        var listener = new TcpListener(IPAddress.Loopback, _port);
        listener.Start();
        BoundPort = ((IPEndPoint)listener.LocalEndpoint).Port;

        var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _listener = listener;
        _cts = cts;

        Log(TunnelLogSeverity.Info,
            $"UDP gateway listening on {BindAddress}:{BoundPort}; DNS {_dnsServer}; " +
            $"outbound interface {_outbound?.Description ?? "automatic"}.");
        _ = Task.Run(() => AcceptLoopAsync(listener, cts.Token), CancellationToken.None);
        return Task.CompletedTask;
    }

    public Task StopAsync()
    {
        var cts = _cts;
        if (cts is null) return Task.CompletedTask;

        cts.Cancel();
        try { _listener?.Stop(); } catch (SocketException) { } catch (ObjectDisposedException) { }

        foreach (var session in _sessions.Keys) session.Close();
        _sessions.Clear();

        cts.Dispose();
        _cts = null;
        _listener = null;
        Log(TunnelLogSeverity.Info, "UDP gateway stopped.");
        return Task.CompletedTask;
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { break; }
                catch (ObjectDisposedException) { break; }
                catch (SocketException ex) when (cancellationToken.IsCancellationRequested)
                {
                    Log(TunnelLogSeverity.Debug, "UDP gateway listener stopped.", ex.Message);
                    break;
                }
                catch (SocketException ex)
                {
                    Interlocked.Increment(ref _errors);
                    Log(TunnelLogSeverity.Warning, "UDP gateway accept failed.", ex.Message);
                    break;
                }

                var session = new Session(this, client, cancellationToken);
                _sessions.TryAdd(session, 0);
                Interlocked.Increment(ref _sessionsTotal);
                _ = Task.Run(() => session.RunAsync(), CancellationToken.None);
            }
        }
        catch (Exception ex)
        {
            Interlocked.Increment(ref _errors);
            Log(TunnelLogSeverity.Error, "UDP gateway listener stopped.", ex.Message);
        }
    }

    private void Log(TunnelLogSeverity severity, string message, string? detail = null)
    {
        var entry = TunnelLogEntry.Create(severity, message, detail);
        _log?.Invoke(entry);
        LogReceived?.Invoke(this, entry);
    }

    private static bool IsPeerDisconnect(Exception ex)
        => ex is OperationCanceledException or ObjectDisposedException or IOException or SocketException;

    private static IPEndPoint ParseDnsEndPoint(string value)
    {
        int separator = value.LastIndexOf(':');
        if (separator > 0 && int.TryParse(value[(separator + 1)..], out int port) &&
            port is > 0 and <= 65535)
        {
            string host = value[..separator].Trim('[', ']');
            if (IPAddress.TryParse(host, out IPAddress? address)) return new IPEndPoint(address, port);
        }

        return IPAddress.TryParse(value, out IPAddress? plain)
            ? new IPEndPoint(plain, 53)
            : new IPEndPoint(IPAddress.Parse("1.1.1.1"), 53);
    }

    private static async Task<bool> ReadExactAsync(
        Stream stream, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer[offset..], cancellationToken).ConfigureAwait(false);
            if (read == 0) return false;
            offset += read;
        }
        return true;
    }

    private static bool IsUnroutable(IPAddress address)
    {
        byte[] b = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            if (b[0] is 0 or 10 or 127) return true;
            if (b[0] == 169 && b[1] == 254) return true;
            if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return true;
            if (b[0] == 192 && b[1] == 168) return true;
            if (b[0] == 100 && b[1] >= 64 && b[1] <= 127) return true;
            return b[0] >= 224;
        }

        if (address.Equals(IPAddress.IPv6Loopback)) return true;
        if ((b[0] & 0xFE) == 0xFC) return true;
        if (b[0] == 0xFE && (b[1] & 0xC0) == 0x80) return true;
        return b.All(value => value == 0);
    }

    private static IPEndPoint ParseEndpoint(bool ipv6, byte[] frame, int offset)
    {
        if (ipv6)
        {
            byte[] bytes = new byte[16];
            Array.Copy(frame, offset, bytes, 0, 16);
            int port = (frame[offset + 16] << 8) | frame[offset + 17];
            return new IPEndPoint(new IPAddress(bytes), port);
        }

        byte[] v4 = new byte[4];
        Array.Copy(frame, offset, v4, 0, 4);
        int v4Port = (frame[offset + 4] << 8) | frame[offset + 5];
        return new IPEndPoint(new IPAddress(v4), v4Port);
    }

    private sealed class Session(UdpGatewayService owner, TcpClient client, CancellationToken cancellationToken)
    {
        private readonly NetworkStream _stream = client.GetStream();
        private readonly SemaphoreSlim _sendLock = new(1, 1);
        private readonly ConcurrentDictionary<int, Conn> _conns = new();
        private readonly byte[] _length = new byte[2];
        private readonly byte[] _frame = new byte[MaxFrameLength];
        private int _closed;

        public int ConnectionCount => _conns.Count;

        public async Task RunAsync()
        {
            string peer = client.Client.RemoteEndPoint?.ToString() ?? "?";
            owner.Log(TunnelLogSeverity.Debug, "UDP gateway session opened.", peer);
            try
            {
                while (!cancellationToken.IsCancellationRequested)
                {
                    if (!await ReadExactAsync(_stream, _length, cancellationToken).ConfigureAwait(false)) break;
                    int length = _length[0] | (_length[1] << 8);
                    if (length < 3 || length > _frame.Length)
                    {
                        Interlocked.Increment(ref owner._errors);
                        owner.Log(TunnelLogSeverity.Warning, "UDP gateway rejected an invalid frame length.",
                            $"peer={peer} length={length}");
                        break;
                    }

                    if (!await ReadExactAsync(_stream, _frame.AsMemory(0, length), cancellationToken)
                            .ConfigureAwait(false)) break;
                    HandleFrame(peer, length);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
            catch (Exception ex) when (IsPeerDisconnect(ex))
            {
                owner.Log(TunnelLogSeverity.Debug, "UDP gateway session disconnected.", $"{peer}: {ex.Message}");
            }
            catch (Exception ex)
            {
                Interlocked.Increment(ref owner._errors);
                owner.Log(TunnelLogSeverity.Warning, "UDP gateway session error.", $"{peer}: {ex.Message}");
            }
            finally
            {
                Close();
                owner._sessions.TryRemove(this, out _);
                owner.Log(TunnelLogSeverity.Debug, "UDP gateway session closed.", peer);
            }
        }

        public void Close()
        {
            if (Interlocked.Exchange(ref _closed, 1) != 0) return;
            foreach (var connection in _conns.Values) connection.Close();
            _conns.Clear();
            try { client.Close(); } catch (SocketException) { } catch (ObjectDisposedException) { }
        }

        private void HandleFrame(string peer, int length)
        {
            byte flags = _frame[0];
            int conId = (_frame[1] << 8) | _frame[2];
            int offset = 3;

            if ((flags & FlagKeepAlive) != 0) return;

            bool ipv6 = (flags & FlagIpv6) != 0;
            int addressLength = ipv6 ? 18 : 6;
            if (offset + addressLength > length)
            {
                Interlocked.Increment(ref owner._errors);
                owner.Log(TunnelLogSeverity.Warning, "UDP gateway rejected a truncated frame.", peer);
                return;
            }

            IPEndPoint requested = ParseEndpoint(ipv6, _frame, offset);
            offset += addressLength;
            int payloadLength = length - offset;

            IPEndTarget target = ResolveTarget(flags, requested);
            if (target.LoopRejected)
            {
                owner.Log(TunnelLogSeverity.Warning,
                    "UDP gateway rejected a loopback target.", $"{peer} -> {requested}");
                return;
            }

            if (!_conns.TryGetValue(conId, out Conn? connection) || connection.NeedsRebind(target.EndPoint, flags, requested))
            {
                connection?.Close();
                _conns.TryRemove(conId, out _);
                if (_conns.Count >= MaxConnsPerSession)
                {
                    owner.Log(TunnelLogSeverity.Warning, "UDP gateway reached the connection limit.", peer);
                    return;
                }

                connection = new Conn(owner, this, conId, requested, target.EndPoint);
                if (!connection.TryOpen())
                {
                    Interlocked.Increment(ref owner._errors);
                    return;
                }
                _conns[conId] = connection;
                Interlocked.Increment(ref owner._connectionsTotal);
                owner.Log(TunnelLogSeverity.Info, "UDP gateway connection opened.",
                    $"{peer} conId={conId} requested={requested} sent={target.EndPoint}");
            }

            try
            {
                int sent = connection.Socket.SendTo(
                    _frame.AsSpan(offset, payloadLength), SocketFlags.None, target.EndPoint);
                Interlocked.Add(ref owner._packetsUp, sent > 0 ? 1 : 0);
                connection.Touch();
            }
            catch (SocketException ex)
            {
                Interlocked.Increment(ref owner._errors);
                owner.Log(TunnelLogSeverity.Warning, "UDP gateway send failed.",
                    $"{target.EndPoint}: {ex.Message}");
            }
        }

        private IPEndTarget ResolveTarget(byte flags, IPEndPoint requested)
        {
            bool dnsPacket = requested.Port == 53 || (flags & FlagDns) != 0;
            if (dnsPacket && ((flags & FlagDns) != 0 || IsUnroutable(requested.Address)))
            {
                return new IPEndTarget(owner._dnsEndPoint, false);
            }

            bool loop = IPAddress.IsLoopback(requested.Address) &&
                        (requested.Port == TunnelEndpoint.Port || requested.Port == DefaultPort);
            return new IPEndTarget(requested, loop);
        }

        public async Task SendToClientAsync(Conn connection, byte[] payload, int length)
        {
            bool ipv6 = connection.Remote.AddressFamily == AddressFamily.InterNetworkV6;
            byte[] ip = connection.Remote.Address.GetAddressBytes();
            int total = 3 + (ipv6 ? 18 : 6) + length;
            byte[] frame = new byte[2 + total];
            frame[0] = (byte)(total & 0xFF);
            frame[1] = (byte)(total >> 8);
            frame[2] = ipv6 ? FlagIpv6 : (byte)0;
            frame[3] = (byte)(connection.ConId >> 8);
            frame[4] = (byte)(connection.ConId & 0xFF);
            Array.Copy(ip, 0, frame, 5, ip.Length);
            int portOffset = 5 + ip.Length;
            frame[portOffset] = (byte)(connection.Remote.Port >> 8);
            frame[portOffset + 1] = (byte)(connection.Remote.Port & 0xFF);
            Array.Copy(payload, 0, frame, portOffset + 2, length);

            await _sendLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await _stream.WriteAsync(frame, cancellationToken).ConfigureAwait(false);
                await _stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _sendLock.Release();
            }
        }

        private readonly record struct IPEndTarget(IPEndPoint EndPoint, bool LoopRejected);
    }

    private sealed class Conn(
        UdpGatewayService owner, Session session, int conId, IPEndPoint remote, IPEndPoint sendTo)
    {
        private long _lastActivity = Environment.TickCount64;
        private int _closed;

        public int ConId { get; } = conId;
        public IPEndPoint Remote { get; } = remote;
        public Socket Socket { get; } = new(
            sendTo.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        public bool NeedsRebind(IPEndPoint target, byte flags, IPEndPoint requested)
            => !Equals(SendTo, target) ||
               ((flags & FlagRebind) != 0 && !Equals(Remote, requested));
        public IPEndPoint SendTo { get; } = sendTo;

        public bool TryOpen()
        {
            try
            {
                Socket.ReceiveTimeout = 250;
                try
                {
                    Socket.ReceiveBufferSize = 1024 * 1024;
                    Socket.SendBufferSize = 1024 * 1024;
                }
                catch (SocketException) { }
                Socket.Bind(LocalEndPoint());
                _ = Task.Run(ReceiveLoop, CancellationToken.None);
                return true;
            }
            catch (SocketException ex)
            {
                owner.Log(TunnelLogSeverity.Warning, "UDP gateway could not open a socket.", ex.Message);
                return false;
            }
        }

        private IPEndPoint LocalEndPoint()
        {
            bool loopback = IPAddress.IsLoopback(SendTo.Address);
            if (!loopback && owner._outbound is not null)
            {
                SocketEgress.Pin(Socket, owner._outbound.InterfaceIndex);
                IPAddress? local = owner._outbound.LocalAddress;
                if (local is not null && local.AddressFamily == SendTo.AddressFamily)
                {
                    return new IPEndPoint(local, 0);
                }
            }

            return new IPEndPoint(
                SendTo.AddressFamily == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any, 0);
        }

        public void Touch() => Interlocked.Exchange(ref _lastActivity, Environment.TickCount64);

        public void Close()
        {
            if (Interlocked.Exchange(ref _closed, 1) != 0) return;
            try { Socket.Close(); } catch (SocketException) { }
        }

        private void ReceiveLoop()
        {
            byte[] buffer = new byte[MaxFrameLength];
            EndPoint from = new IPEndPoint(
                SendTo.AddressFamily == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any, 0);

            while (Volatile.Read(ref _closed) == 0)
            {
                int read;
                try
                {
                    read = Socket.ReceiveFrom(buffer, ref from);
                }
                catch (SocketException ex) when (ex.SocketErrorCode == SocketError.TimedOut)
                {
                    if (Environment.TickCount64 - Interlocked.Read(ref _lastActivity) >
                        IdleTimeout.TotalMilliseconds) break;
                    continue;
                }
                catch (SocketException) { break; }
                catch (ObjectDisposedException) { break; }

                if (read <= 0) continue;
                Touch();
                Interlocked.Increment(ref owner._packetsDown);
                try
                {
                    session.SendToClientAsync(this, buffer, read)
                        .GetAwaiter().GetResult();
                }
                catch (Exception)
                {
                    break;
                }
            }

            Close();
        }
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);
}
