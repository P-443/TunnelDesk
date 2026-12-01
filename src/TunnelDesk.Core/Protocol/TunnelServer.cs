using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.DevTunnels.Ssh;
using Microsoft.DevTunnels.Ssh.Algorithms;
using Microsoft.DevTunnels.Ssh.Events;
using Microsoft.DevTunnels.Ssh.Messages;
using TunnelDesk.Core.Forwarding;
using TunnelDesk.Core.Logging;
using TunnelDesk.Core.Models;
using TunnelDesk.Core.Networking;
using TunnelDesk.Core.Security;

namespace TunnelDesk.Core.Protocol;

/// <summary>
/// Native SSH2 server. No OpenSSH, PuTTY, Python or external process is involved.
/// </summary>
public sealed class TunnelServer : IAsyncDisposable
{
    private readonly List<IPEndPoint> _listeners = [];
    private readonly List<SshServerSession> _sessions = [];
    private readonly object _sessionLock = new();
    private readonly TunnelMetrics _metrics = new();
    private readonly TraceSource _trace = new("TunnelDesk.Ssh", SourceLevels.Warning);
    private TcpListener? _listener;
    private Task? _acceptLoop;
    private CancellationTokenSource? _cts;
    private TunnelServerOptions? _options;
    private UdpGatewayService? _udpGateway;
    private OutboundInterface _outbound = OutboundRouting.Detect();
    private DnsResolver? _dnsResolver;
    private OutboundConnector? _outboundConnector;
    private int _tlsSessions;
    private string? _lastError;

    public TunnelServer()
    {
        _trace.Listeners.Add(new TunnelTraceListener(entry => LogReceived?.Invoke(this, entry)));
    }

    public event EventHandler<TunnelLogEntry>? LogReceived;
    public TunnelMetrics Metrics => _metrics;
    public bool IsRunning => _cts is not null && !_cts.IsCancellationRequested;
    public IReadOnlyList<IPEndPoint> ListenerEndpoints => _listeners;
    public OutboundInterface OutboundInterface => _outbound;

    public async Task<TunnelStatusSnapshot> StartAsync(
        TunnelServerOptions options, CancellationToken cancellationToken = default)
    {
        if (IsRunning) return GetSnapshot();

        var address = IPAddress.Parse(options.BindAddress);
        string pem = await new HostKeyStore(options.HostKeyPath)
            .LoadOrCreateAsync(cancellationToken).ConfigureAwait(false);

        using var rawKey = RSA.Create();
        rawKey.ImportFromPem(pem);
        var hostKey = new Rsa.KeyPair();
        hostKey.ImportParameters(rawKey.ExportParameters(includePrivateParameters: true));

        _outbound = OutboundRouting.Detect(options.OutboundInterfaceName);
        string dnsServer = string.IsNullOrWhiteSpace(options.DnsServer)
            ? _outbound.DnsServer
            : options.DnsServer!;
        _dnsResolver = new DnsResolver(
            [dnsServer], _outbound, entry => LogReceived?.Invoke(this, entry));
        _outboundConnector = new OutboundConnector(
            _outbound, _dnsResolver, entry => LogReceived?.Invoke(this, entry));
        Log(TunnelLogSeverity.Info,
            $"Selected primary outbound interface: {_outbound.Description}. " +
            "NetMod/TAP/Wintun/VPN adapters are ignored for auto-detection.");

        var config = BuildConfiguration();
        var credentials = new SshServerCredentials([hostKey]);

        var listener = new TcpListener(address, options.Port);
        listener.Start();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        _listener = listener;
        _cts = cts;
        _options = options;
        _lastError = null;
        _listeners.Clear();
        _listeners.Add((IPEndPoint)listener.LocalEndpoint);

        Log(TunnelLogSeverity.Info,
            $"Outbound interface: {_outbound.Description}; DNS {dnsServer}; outbound TCP is bound to " +
            (string.IsNullOrEmpty(_outbound.IPv4) ? "the automatic route." : $"{_outbound.IPv4}."));
        StartUdpGateway(options, dnsServer, cts.Token);

        _acceptLoop = Task.Run(() => AcceptLoopAsync(config, credentials, cts.Token), CancellationToken.None);

        Log(TunnelLogSeverity.Info,
            $"Native SSH2 server listening on {listener.LocalEndpoint}; raw SSH + TLS/SNI; user {options.UserName}.");
        return GetSnapshot();
    }

    private SshSessionConfiguration BuildConfiguration()
    {
        var config = new SshSessionConfiguration(useSecurity: true);
        config.AuthenticationMethods.Clear();
        config.AuthenticationMethods.Add(AuthenticationMethods.Password);

        var loopGuard = new LoopGuard(() => _listeners, entry => LogReceived?.Invoke(this, entry));
        config.AddService(typeof(GuardedPortForwardingService),
            new PortForwardingGuardConfig(
                loopGuard, _metrics, entry => LogReceived?.Invoke(this, entry), _outboundConnector));
        return config;
    }

    private void StartUdpGateway(TunnelServerOptions options, string dnsServer, CancellationToken cancellationToken)
    {
        var gateway = new UdpGatewayService(
            options.UdpGatewayPort,
            dnsServer,
            entry => LogReceived?.Invoke(this, entry),
            _outbound);
        try
        {
            gateway.StartAsync(cancellationToken).GetAwaiter().GetResult();
            _udpGateway = gateway;
        }
        catch (SocketException ex)
        {
            Log(TunnelLogSeverity.Warning,
                $"UDP gateway could not bind {UdpGatewayService.BindAddress}:{options.UdpGatewayPort}; " +
                "UDP/games will be unavailable. SSH continues normally.", ex.Message);
        }
    }

    private async Task<(Stream Stream, bool IsTls)> WrapTransportAsync(
        TcpClient client, CancellationToken cancellationToken)
    {
        NetworkStream raw = client.GetStream();
        byte[] first = new byte[1];
        int read = await raw.ReadAsync(first.AsMemory(0, 1), cancellationToken).ConfigureAwait(false);
        if (read == 0) throw new EndOfStreamException("Client closed before sending SSH or TLS.");

        var replay = new ReplayStream(raw, first[0]);
        if (first[0] != 0x16) return (replay, false);

        var ssl = new SslStream(replay, leaveInnerStreamOpen: true);
        var options = new SslServerAuthenticationOptions
        {
            ClientCertificateRequired = false,
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            ServerCertificateSelectionCallback = (_, hostName) =>
            {
                string host = SniCertificateFactory.Normalize(hostName);
                Log(TunnelLogSeverity.Info, $"TLS/SNI negotiated for '{host}'.");
                return SniCertificateFactory.GetOrCreate(host);
            }
        };

        await ssl.AuthenticateAsServerAsync(options, cancellationToken).ConfigureAwait(false);
        Interlocked.Increment(ref _tlsSessions);
        return (ssl, true);
    }

    private async Task AcceptLoopAsync(
        SshSessionConfiguration config,
        SshServerCredentials credentials,
        CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener!.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { break; }
                catch (ObjectDisposedException) { break; }
                catch (SocketException ex)
                {
                    _lastError = ex.Message;
                    _metrics.AddError();
                    Log(TunnelLogSeverity.Error, "SSH accept failed.", ex.Message);
                    break;
                }

                var session = new SshServerSession(config, _trace) { Credentials = credentials };
                var sessionClosed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                session.Authenticating += (_, e) => OnAuthenticating(e);
                session.Request += (_, e) => OnSessionRequest(e);
                session.ClientAuthenticated += (_, _) => Log(TunnelLogSeverity.Info, "SSH client authenticated.");
                session.Closed += (_, _) =>
                {
                    lock (_sessionLock) _sessions.Remove(session);
                    sessionClosed.TrySetResult(true);
                    Log(TunnelLogSeverity.Debug, "SSH session closed.");
                };

                lock (_sessionLock) _sessions.Add(session);

                _ = Task.Run(async () =>
                {
                    try
                    {
                        var (transport, isTls) = await WrapTransportAsync(client, cancellationToken)
                            .ConfigureAwait(false);
                        if (isTls) Log(TunnelLogSeverity.Info, "TLS transport established; SSH over TLS.");
                        await session.ConnectAsync(transport, cancellationToken).ConfigureAwait(false);
                        await sessionClosed.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
                    catch (Exception ex) when (IsPeerDisconnect(ex))
                    {
                        Log(TunnelLogSeverity.Debug, "SSH client disconnected.", ex.Message);
                    }
                    catch (Exception ex)
                    {
                        _metrics.AddError();
                        Log(TunnelLogSeverity.Error, "SSH session failed.", ex.Message);
                        try
                        {
                            await session.CloseAsync(SshDisconnectReason.ProtocolError, ex).ConfigureAwait(false);
                        }
                        catch { }
                    }
                    finally
                    {
                        client.Dispose();
                        sessionClosed.TrySetResult(true);
                        lock (_sessionLock) _sessions.Remove(session);
                    }
                }, CancellationToken.None);
            }
        }
        catch (Exception ex)
        {
            _lastError = ex.Message;
            _metrics.AddError();
            Log(TunnelLogSeverity.Error, "SSH listener stopped.", ex.Message);
        }
    }

    private void OnAuthenticating(SshAuthenticatingEventArgs e)
    {
        var options = _options;
        bool accepted = false;
        if (options is not null && e.AuthenticationType == SshAuthenticationType.ClientPassword)
        {
            accepted = FixedTimeEquals(e.Username, options.UserName) &&
                       FixedTimeEquals(e.Password, options.Password);
        }

        e.AuthenticationTask = Task.FromResult<ClaimsPrincipal?>(accepted
            ? new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.Name, e.Username ?? string.Empty)], "password"))
            : null);

        if (!accepted)
        {
            _metrics.AddError();
            _lastError = "Authentication failed.";
            Log(TunnelLogSeverity.Warning,
                $"Rejected SSH {e.AuthenticationType} attempt for '{e.Username ?? "<none>"}'.");
        }
    }

    private void OnSessionRequest(SshRequestEventArgs<SessionRequestMessage> e)
    {
        if (e.RequestType is "tcpip-forward" or "cancel-tcpip-forward")
        {
            e.IsAuthorized = e.Principal?.Identity?.IsAuthenticated == true;
        }
    }

    private static bool FixedTimeEquals(string? left, string? right)
    {
        if (left is null || right is null) return false;
        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(left), Encoding.UTF8.GetBytes(right));
    }

    private static bool IsPeerDisconnect(Exception ex)
    {
        if (ex is OperationCanceledException or ObjectDisposedException) return true;
        if (ex is SocketException socket)
        {
            return socket.SocketErrorCode is SocketError.ConnectionReset or SocketError.ConnectionAborted
                or SocketError.Shutdown or SocketError.OperationAborted or SocketError.TimedOut
                or SocketError.NetworkReset or SocketError.ConnectionRefused;
        }

        if (ex is IOException io && io.InnerException is SocketException innerSocket)
        {
            return IsPeerDisconnect(innerSocket);
        }

        if (ex is AggregateException aggregate)
        {
            return aggregate.Flatten().InnerExceptions.Any(IsPeerDisconnect);
        }

        if (ex is SshConnectionException ssh)
        {
            return ssh.DisconnectReason is SshDisconnectReason.ConnectionLost
                or SshDisconnectReason.ByApplication
                or SshDisconnectReason.HostNotAllowedToConnect;
        }

        return ex.InnerException is not null && IsPeerDisconnect(ex.InnerException);
    }

    public TunnelStatusSnapshot GetSnapshot()
    {
        var options = _options ?? new TunnelServerOptions();
        var snapshot = _metrics.Snapshot(IsRunning, options.BindAddress, options.Port, options.UserName, _lastError);
        var udp = _udpGateway?.Stats;
        return snapshot with
        {
            UdpGatewayActive = _udpGateway?.IsRunning == true,
            UdpGatewayPort = udp?.Port ?? 0,
            UdpPacketsUp = udp?.PacketsUp ?? 0,
            UdpPacketsDown = udp?.PacketsDown ?? 0,
            TlsSessions = Volatile.Read(ref _tlsSessions)
        };
    }

    public async Task StopAsync()
    {
        var cts = _cts;
        if (cts is null) return;

        cts.Cancel();
        try { _listener?.Stop(); } catch { }

        if (_acceptLoop is not null)
        {
            try { await _acceptLoop.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
            catch { }
        }

        SshServerSession[] sessions;
        lock (_sessionLock)
        {
            sessions = _sessions.ToArray();
            _sessions.Clear();
        }

        foreach (var session in sessions)
        {
            try { await session.CloseAsync(SshDisconnectReason.ByApplication, "Server stopped.").ConfigureAwait(false); }
            catch { }
            session.Dispose();
        }

        var udp = _udpGateway;
        if (udp is not null)
        {
            await udp.DisposeAsync().ConfigureAwait(false);
            _udpGateway = null;
        }

        cts.Dispose();
        _cts = null;
        _listener = null;
        _acceptLoop = null;
        _listeners.Clear();
        _dnsResolver = null;
        _outboundConnector = null;
        Log(TunnelLogSeverity.Info, "TunnelDesk SSH2 server stopped.");
    }

    private void Log(TunnelLogSeverity severity, string message, string? detail = null)
        => LogReceived?.Invoke(this, TunnelLogEntry.Create(severity, message, detail));

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _trace.Listeners.Clear();
        _trace.Close();
    }

    private sealed class TunnelTraceListener(Action<TunnelLogEntry> log) : TraceListener
    {
        public override void Write(string? message) { }

        public override void WriteLine(string? message)
        {
            if (!string.IsNullOrWhiteSpace(message)) log(TunnelLogEntry.Create(TunnelLogSeverity.Debug, "SSH: " + message));
        }

        public override void TraceEvent(
            TraceEventCache? eventCache, string source, TraceEventType severity, int id, string? message)
        {
            if (string.IsNullOrWhiteSpace(message)) return;
            if (LooksLikePeerDisconnect(message))
            {
                log(TunnelLogEntry.Create(TunnelLogSeverity.Debug,
                    "SSH peer disconnected.",
                    SummarizeDisconnect(message)));
                return;
            }

            log(TunnelLogEntry.Create(ToSeverity(severity), "SSH: " + message));
        }

        private static bool LooksLikePeerDisconnect(string message)
            => message.Contains("Connection lost", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("10054", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("forcibly closed by the remote host", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("Connection reset by peer", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("OperationCanceledException", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("TaskCanceledException", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("operation was canceled", StringComparison.OrdinalIgnoreCase);

        private static string SummarizeDisconnect(string message)
        {
            string firstLine = message.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)[0];
            return firstLine.Length > 220 ? firstLine[..220] + "..." : firstLine;
        }

        private static TunnelLogSeverity ToSeverity(TraceEventType severity) => severity switch
        {
            TraceEventType.Error or TraceEventType.Critical => TunnelLogSeverity.Error,
            TraceEventType.Warning => TunnelLogSeverity.Warning,
            TraceEventType.Information => TunnelLogSeverity.Info,
            _ => TunnelLogSeverity.Debug,
        };
    }
}
