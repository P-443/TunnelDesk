using System.Net;
using System.Net.Sockets;
using TunnelDesk.Core.Diagnostics;

namespace TunnelDesk.Core.Networking;

public sealed class ConnectionPolicy
{
    private readonly Func<IReadOnlyCollection<IPEndPoint>> _localForwardEndpoints;
    private readonly TunnelLog _log;

    public ConnectionPolicy(IPEndPoint serverEndpoint, Func<IReadOnlyCollection<IPEndPoint>> localForwardEndpoints, TunnelLog log)
    {
        ServerEndpoint = serverEndpoint;
        _localForwardEndpoints = localForwardEndpoints;
        _log = log;
    }

    public IPEndPoint ServerEndpoint { get; }
    public IPAddress? OutboundSourceAddress { get; init; }

    public async Task<PolicyResult> ValidateDestinationAsync(string host, int port, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(host) || port is <= 0 or > 65535)
        {
            return PolicyResult.Denied("Invalid destination.");
        }

        IPAddress[] addresses;
        if (IPAddress.TryParse(host, out var parsed))
        {
            addresses = [parsed];
        }
        else
        {
            addresses = await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false);
        }

        foreach (var address in addresses.Where(item => item.AddressFamily == AddressFamily.InterNetwork))
        {
            if (IsSameEndpoint(address, port, ServerEndpoint) ||
                _localForwardEndpoints().Any(endpoint => IsSameEndpoint(address, port, endpoint)))
            {
                _log.Warning("loop-prevention", $"Denied recursive route to {host}:{port}.");
                return PolicyResult.Denied("Loop prevention rejected the destination.");
            }
        }

        var selected = addresses.FirstOrDefault(item => item.AddressFamily == AddressFamily.InterNetwork);
        return selected is null
            ? PolicyResult.Denied("No IPv4 address was available for the destination.")
            : PolicyResult.Allowed(new IPEndPoint(selected, port));
    }

    private static bool IsSameEndpoint(IPAddress address, int port, IPEndPoint endpoint)
    {
        if (port != endpoint.Port)
        {
            return false;
        }

        if (endpoint.Address.Equals(IPAddress.Any))
        {
            return IPAddress.IsLoopback(address) || address.Equals(IPAddress.Loopback);
        }

        return endpoint.Address.Equals(address) ||
               (IPAddress.IsLoopback(endpoint.Address) && IPAddress.IsLoopback(address));
    }
}

public sealed record PolicyResult(bool IsAllowed, IPEndPoint? Endpoint, string? DenialReason)
{
    public static PolicyResult Allowed(IPEndPoint endpoint) => new(true, endpoint, null);
    public static PolicyResult Denied(string reason) => new(false, null, reason);
}
