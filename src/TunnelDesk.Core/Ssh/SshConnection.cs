using System.Buffers;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using TunnelDesk.Core.Configuration;
using TunnelDesk.Core.Diagnostics;
using TunnelDesk.Core.Networking;

namespace TunnelDesk.Core.Ssh;

internal sealed class SshConnection
{
    private readonly TcpClient _client;
    private readonly TunnelSettings _settings;
    private readonly ConnectionPolicy _policy;
    private readonly ForwardingRegistry _forwarding;
    private readonly TunnelLog _log;
    private readonly TunnelMetrics _metrics;
    private readonly ConcurrentDictionary<string, ChannelState> _channels = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly string _connectionId = Guid.NewGuid().ToString("N")[..8];

    public SshConnection(
        TcpClient client,
        TunnelSettings settings,
        ConnectionPolicy policy,
        ForwardingRegistry forwarding,
        TunnelLog log,
        TunnelMetrics metrics)
    {
        _client = client;
        _settings = settings;
        _policy = policy;
        _forwarding = forwarding;
        _log = log;
        _metrics = metrics;
    }

    public async Task RunAsync(CancellationToken serverCancellation)
    {
        using var connectionScope = _metrics.TrackConnection();
        using var client = _client;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(serverCancellation);
        linked.CancelAfter(TimeSpan.FromMinutes(30));
        var stream = client.GetStream();
        try
        {
            await WriteLineAsync(stream, SshProtocol.ServerIdentification, linked.Token).ConfigureAwait(false);
            var clientId = await ReadLineAsync(stream, linked.Token).ConfigureAwait(false);
            if (!clientId.StartsWith("SSH-2.0-", StringComparison.Ordinal))
            {
                await WriteLineAsync(stream, "DISCONNECT invalid-identification", linked.Token).ConfigureAwait(false);
                return;
            }

            var auth = await ReadLineAsync(stream, linked.Token).WaitAsync(TimeSpan.FromSeconds(15), linked.Token).ConfigureAwait(false);
            if (!Authenticate(auth))
            {
                _log.Warning("authentication", "Authentication failed.", _connectionId);
                await WriteLineAsync(stream, "AUTHFAIL", linked.Token).ConfigureAwait(false);
                return;
            }

            _log.Info("authentication", "Client authenticated.", _connectionId);
            await WriteLineAsync(stream, "AUTHOK", linked.Token).ConfigureAwait(false);
            while (!linked.IsCancellationRequested)
            {
                var line = await ReadLineAsync(stream, linked.Token).ConfigureAwait(false);
                if (line.Length == 0)
                {
                    continue;
                }

                var parts = line.Split(' ', 4, StringSplitOptions.RemoveEmptyEntries);
                switch (parts[0])
                {
                    case "DIRECT" when parts.Length == 4 && int.TryParse(parts[3], out var port):
                        await OpenDirectAsync(stream, parts[1], parts[2], port, linked.Token).ConfigureAwait(false);
                        break;
                    case "DATA" when parts.Length == 3 && int.TryParse(parts[2], out var length):
                        await ReceiveDataAsync(stream, parts[1], length, linked.Token).ConfigureAwait(false);
                        break;
                    case "EOF" when parts.Length == 2:
                        ReceiveEof(parts[1]);
                        break;
                    case "CLOSE" when parts.Length == 2:
                        CloseChannel(parts[1]);
                        break;
                    case "REMOTE" when parts.Length == 3 && int.TryParse(parts[2], out var remotePort):
                        await StartRemoteAsync(stream, IPAddress.Parse(parts[1]), remotePort, linked.Token).ConfigureAwait(false);
                        break;
                    case "CANCEL" when parts.Length == 2 && int.TryParse(parts[1], out var cancelPort):
                        await WriteLineAsync(stream, _forwarding.StopListener(cancelPort) ? $"CANCELOK {cancelPort}" : $"CANCELFAIL {cancelPort}", linked.Token).ConfigureAwait(false);
                        break;
                    case "EXIT":
                        return;
                    default:
                        await WriteLineAsync(stream, "ERROR unsupported-request", linked.Token).ConfigureAwait(false);
                        break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            _log.Info("connection", "Connection cancelled.", _connectionId);
        }
        catch (EndOfStreamException)
        {
            _log.Info("connection", "Connection closed by peer.", _connectionId);
        }
        catch (Exception ex)
        {
            _log.Warning("connection", $"Connection ended: {ex.Message}", _connectionId);
        }
        finally
        {
            foreach (var channel in _channels.Keys)
            {
                CloseChannel(channel);
            }
        }
    }

    private bool Authenticate(string line)
    {
        var parts = line.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 3 || parts[0] != "AUTH")
        {
            return false;
        }

        var user = Decode(parts[1]);
        var pass = Decode(parts[2]);
        return FixedTimeEquals(user, _settings.Username) && FixedTimeEquals(pass, _settings.Password);
    }

    private async Task OpenDirectAsync(NetworkStream stream, string id, string host, int port, CancellationToken cancellationToken)
    {
        if (_channels.Count >= _settings.MaxChannelsPerConnection)
        {
            await WriteLineAsync(stream, $"FAIL {id} channel-limit", cancellationToken).ConfigureAwait(false);
            return;
        }

        var result = await _policy.ValidateDestinationAsync(host, port, cancellationToken).ConfigureAwait(false);
        if (!result.IsAllowed || result.Endpoint is null)
        {
            await WriteLineAsync(stream, $"FAIL {id} {Sanitize(result.DenialReason ?? "denied")}", cancellationToken).ConfigureAwait(false);
            return;
        }

        var socket = new TcpClient(result.Endpoint.AddressFamily);
        if (_policy.OutboundSourceAddress is not null)
        {
            socket.Client.Bind(new IPEndPoint(_policy.OutboundSourceAddress, 0));
        }

        await socket.ConnectAsync(result.Endpoint, cancellationToken).ConfigureAwait(false);
        AddChannel(stream, id, socket, cancellationToken);
        await WriteLineAsync(stream, $"OPEN {id}", cancellationToken).ConfigureAwait(false);
        _log.Info("direct-tcpip", $"Opened direct channel to {host}:{port}.", _connectionId, id);
    }

    private async Task StartRemoteAsync(NetworkStream stream, IPAddress bind, int port, CancellationToken cancellationToken)
    {
        var actual = await _forwarding.StartListenerAsync(bind, port, accepted: async (tcp, token) =>
        {
            var id = "r" + Guid.NewGuid().ToString("N")[..10];
            AddChannel(stream, id, tcp, token);
            var remote = tcp.Client.RemoteEndPoint as IPEndPoint;
            await WriteLineAsync(stream, $"INCOMING {id} {remote?.Address ?? IPAddress.None} {remote?.Port ?? 0}", token).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
        await WriteLineAsync(stream, $"REMOTEOK {actual}", cancellationToken).ConfigureAwait(false);
    }

    private void AddChannel(NetworkStream clientStream, string id, TcpClient socket, CancellationToken cancellationToken)
    {
        var state = new ChannelState(socket, _metrics.TrackChannel());
        if (!_channels.TryAdd(id, state))
        {
            socket.Dispose();
            state.Dispose();
            throw new InvalidOperationException($"Channel {id} already exists.");
        }

        _ = Task.Run(() => ReadSocketAsync(clientStream, id, state, cancellationToken), cancellationToken);
    }

    private async Task ReadSocketAsync(NetworkStream clientStream, string id, ChannelState state, CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(16 * 1024);
        try
        {
            var socketStream = state.Socket.GetStream();
            while (!cancellationToken.IsCancellationRequested)
            {
                var read = await socketStream.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    state.SocketEof = true;
                    await WriteLineAsync(clientStream, $"EOF {id}", cancellationToken).ConfigureAwait(false);
                    break;
                }

                _metrics.AddToClient(read);
                await WriteLineAsync(clientStream, $"DATA {id} {read}", cancellationToken).ConfigureAwait(false);
                await WriteRawAsync(clientStream, buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
        {
            // Normal tunnel teardown.
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private async Task ReceiveDataAsync(NetworkStream stream, string id, int length, CancellationToken cancellationToken)
    {
        if (length < 0 || length > SshProtocol.MaxPayloadLength)
        {
            throw new InvalidDataException("Payload length is outside the configured bounds.");
        }

        var payload = new byte[length];
        await ReadExactAsync(stream, payload, cancellationToken).ConfigureAwait(false);
        if (!_channels.TryGetValue(id, out var channel))
        {
            return;
        }

        await channel.Socket.GetStream().WriteAsync(payload, cancellationToken).ConfigureAwait(false);
        _metrics.AddFromClient(length);
    }

    private void ReceiveEof(string id)
    {
        if (_channels.TryGetValue(id, out var channel))
        {
            channel.ClientEof = true;
            try
            {
                channel.Socket.Client.Shutdown(SocketShutdown.Send);
            }
            catch (SocketException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    private void CloseChannel(string id)
    {
        if (_channels.TryRemove(id, out var channel))
        {
            channel.Dispose();
            _log.Info("channel", "Channel closed.", _connectionId, id);
        }
    }

    private async Task WriteLineAsync(NetworkStream stream, string line, CancellationToken cancellationToken)
    {
        var bytes = Encoding.ASCII.GetBytes(line + "\n");
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task WriteRawAsync(NetworkStream stream, ReadOnlyMemory<byte> payload, CancellationToken cancellationToken)
    {
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await stream.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private static async Task<string> ReadLineAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        var buffer = new List<byte>();
        var one = new byte[1];
        while (true)
        {
            var read = await stream.ReadAsync(one, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                throw new EndOfStreamException();
            }

            if (one[0] == (byte)'\n')
            {
                if (buffer.Count > 0 && buffer[^1] == (byte)'\r')
                {
                    buffer.RemoveAt(buffer.Count - 1);
                }

                return Encoding.ASCII.GetString(buffer.ToArray());
            }

            buffer.Add(one[0]);
            if (buffer.Count > SshProtocol.MaxLineLength)
            {
                throw new InvalidDataException("Line length exceeded.");
            }
        }
    }

    private static async Task ReadExactAsync(NetworkStream stream, byte[] payload, CancellationToken cancellationToken)
    {
        var offset = 0;
        while (offset < payload.Length)
        {
            var read = await stream.ReadAsync(payload.AsMemory(offset), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                throw new EndOfStreamException();
            }

            offset += read;
        }
    }

    private static string Decode(string value) => Encoding.UTF8.GetString(Convert.FromBase64String(value));

    private static bool FixedTimeEquals(string left, string right)
    {
        var leftBytes = Encoding.UTF8.GetBytes(left);
        var rightBytes = Encoding.UTF8.GetBytes(right);
        return CryptographicOperations.FixedTimeEquals(leftBytes, rightBytes);
    }

    private static string Sanitize(string value) => value.Replace(" ", "-", StringComparison.Ordinal);

    private sealed class ChannelState(TcpClient socket, IDisposable metricScope) : IDisposable
    {
        public TcpClient Socket { get; } = socket;
        public bool ClientEof { get; set; }
        public bool SocketEof { get; set; }

        public void Dispose()
        {
            Socket.Dispose();
            metricScope.Dispose();
        }
    }
}
