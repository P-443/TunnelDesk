using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using TunnelDesk.Core.Logging;

namespace TunnelDesk.Core.Networking;

/// <summary>
/// Small DNS client that asks the interface's upstream server directly instead of the
/// Windows resolver. A local VPN client can rewrite the system DNS to a loopback address;
/// querying the physical uplink keeps hostname forwarding working in that case.
/// </summary>
public sealed class DnsResolver
{
    private static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromMinutes(5);
    private static readonly string[] PublicFallbacks = ["1.1.1.1", "8.8.8.8"];

    private readonly IReadOnlyList<IPEndPoint> _servers;
    private readonly OutboundInterface? _outbound;
    private readonly Action<TunnelLogEntry>? _log;
    private readonly ConcurrentDictionary<string, CacheEntry> _cache =
        new(StringComparer.OrdinalIgnoreCase);

    public DnsResolver(
        IEnumerable<string> servers,
        OutboundInterface? outbound = null,
        Action<TunnelLogEntry>? log = null)
    {
        _outbound = outbound;
        _log = log;
        var endpoints = new List<IPEndPoint>();
        foreach (string server in servers.Concat(PublicFallbacks))
        {
            if (!IPEndPoint.TryParse(NormalizeServer(server), out IPEndPoint? endpoint)) continue;
            if (endpoints.Any(e => e.Address.Equals(endpoint!.Address))) continue;
            endpoints.Add(endpoint!);
        }

        _servers = endpoints;
    }

    public async Task<IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken = default)
    {
        string name = host.Trim().TrimEnd('.');
        if (string.IsNullOrEmpty(name)) throw new InvalidOperationException("DNS host is empty.");

        if (IPAddress.TryParse(name, out IPAddress? literal)) return [literal];
        if (name.Equals("localhost", StringComparison.OrdinalIgnoreCase))
        {
            return [IPAddress.Loopback, IPAddress.IPv6Loopback];
        }

        if (_cache.TryGetValue(name, out CacheEntry? cached) &&
            cached is not null && cached.Expires > DateTimeOffset.UtcNow)
        {
            return cached.Addresses;
        }

        string ascii = ToAscii(name);
        foreach (IPEndPoint server in _servers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                IPAddress[] addresses = await QueryAsync(server, ascii, cancellationToken).ConfigureAwait(false);
                if (addresses.Length == 0) continue;

                _cache[name] = new CacheEntry(addresses, DateTimeOffset.UtcNow + CacheLifetime);
                _log?.Invoke(TunnelLogEntry.Create(TunnelLogSeverity.Debug,
                    $"DNS {name} -> {string.Join(", ", addresses.Select(a => a.ToString()))} via {server.Address}."));
                return addresses;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex) when (ex is SocketException or IOException or InvalidOperationException or FormatException)
            {
                _log?.Invoke(TunnelLogEntry.Create(TunnelLogSeverity.Debug,
                    $"DNS query to {server.Address} failed for {name}.", ex.Message));
            }
        }

        IPAddress[] system = await ResolveWithSystemAsync(name, cancellationToken).ConfigureAwait(false);
        if (system.Length > 0)
        {
            _cache[name] = new CacheEntry(system, DateTimeOffset.UtcNow + CacheLifetime);
            _log?.Invoke(TunnelLogEntry.Create(TunnelLogSeverity.Debug,
                $"DNS {name} -> {string.Join(", ", system.Select(a => a.ToString()))} via system resolver."));
        }

        return system;
    }

    private async Task<IPAddress[]> ResolveWithSystemAsync(string name, CancellationToken cancellationToken)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            IPAddress[] addresses = await Dns.GetHostAddressesAsync(name, timeout.Token).ConfigureAwait(false);
            return addresses
                .Where(a => a.AddressFamily is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6)
                .Distinct()
                .ToArray();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException or ArgumentException)
        {
            return [];
        }
    }

    private async Task<IPAddress[]> QueryAsync(
        IPEndPoint server, string name, CancellationToken cancellationToken)
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        if (!IPAddress.IsLoopback(server.Address))
        {
            SocketEgress.Pin(socket, _outbound?.InterfaceIndex ?? 0);
            IPAddress? local = _outbound?.LocalAddress;
            if (local is not null && local.AddressFamily == AddressFamily.InterNetwork)
            {
                try { socket.Bind(new IPEndPoint(local, 0)); }
                catch (SocketException) { }
            }
        }

        socket.Connect(server);
        int id = Random.Shared.Next(0, ushort.MaxValue);
        byte[] query = BuildQuery(id, name);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(QueryTimeout);
        await socket.SendAsync(query, SocketFlags.None, timeout.Token).ConfigureAwait(false);

        byte[] response = new byte[1500];
        int read = await socket.ReceiveAsync(response, SocketFlags.None, timeout.Token).ConfigureAwait(false);
        return ParseResponse(response, read, id);
    }

    private static byte[] BuildQuery(int id, string name)
    {
        using var buffer = new MemoryStream();
        buffer.WriteByte((byte)(id >> 8));
        buffer.WriteByte((byte)(id & 0xFF));
        buffer.WriteByte(0x01); // recursion desired
        buffer.WriteByte(0x00);
        buffer.WriteByte(0x00);
        buffer.WriteByte(0x01); // one question
        buffer.WriteByte(0x00);
        buffer.WriteByte(0x00); // answers
        buffer.WriteByte(0x00);
        buffer.WriteByte(0x00); // authority
        buffer.WriteByte(0x00);
        buffer.WriteByte(0x00); // additional

        foreach (string label in name.Split('.'))
        {
            byte[] bytes = Encoding.ASCII.GetBytes(label);
            if (bytes.Length is 0 or > 63) throw new FormatException($"Invalid DNS label in '{name}'.");
            buffer.WriteByte((byte)bytes.Length);
            buffer.Write(bytes);
        }
        buffer.WriteByte(0);
        buffer.WriteByte(0x00);
        buffer.WriteByte(0x01); // type A
        buffer.WriteByte(0x00);
        buffer.WriteByte(0x01); // class IN
        return buffer.ToArray();
    }

    private static IPAddress[] ParseResponse(byte[] buffer, int length, int expectedId)
    {
        ReadOnlySpan<byte> response = buffer.AsSpan(0, length);
        if (response.Length < 12) return [];
        int id = (response[0] << 8) | response[1];
        if (id != expectedId) return [];

        int flags = (response[2] << 8) | response[3];
        if ((flags & 0x8000) == 0) return []; // not a response
        if ((flags & 0x000F) != 0) return []; // rcode != NOERROR

        int questions = (response[4] << 8) | response[5];
        int answers = (response[6] << 8) | response[7];
        if (answers == 0) return [];

        int offset = 12;
        for (int i = 0; i < questions; i++)
        {
            if (!TrySkipName(response, ref offset)) return [];
            offset += 4;
            if (offset > response.Length) return [];
        }

        var addresses = new List<IPAddress>();
        for (int i = 0; i < answers; i++)
        {
            if (!TrySkipName(response, ref offset) || offset + 10 > response.Length) break;
            int type = (response[offset] << 8) | response[offset + 1];
            int dataLength = (response[offset + 8] << 8) | response[offset + 9];
            offset += 10;
            if (offset + dataLength > response.Length) break;

            if (type == 1 && dataLength == 4)
            {
                var address = new IPAddress(response.Slice(offset, 4));
                if (!addresses.Contains(address)) addresses.Add(address);
            }

            offset += dataLength;
        }

        return addresses.ToArray();
    }

    private static bool TrySkipName(ReadOnlySpan<byte> message, ref int offset)
    {
        while (offset < message.Length)
        {
            byte length = message[offset];
            if (length == 0)
            {
                offset++;
                return true;
            }

            if ((length & 0xC0) == 0xC0)
            {
                offset += 2;
                return offset <= message.Length;
            }

            offset += length + 1;
        }

        return false;
    }

    private static string NormalizeServer(string value)
    {
        string server = value.Trim();
        return server.Contains(':') ? server : $"{server}:53";
    }

    private static string ToAscii(string name)
    {
        try { return new IdnMapping().GetAscii(name); }
        catch (ArgumentException) { return name; }
    }

    private sealed record CacheEntry(IPAddress[] Addresses, DateTimeOffset Expires);
}
