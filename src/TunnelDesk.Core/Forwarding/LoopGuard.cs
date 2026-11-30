using System.Net;
using System.Net.Sockets;
using TunnelDesk.Core.Logging;

namespace TunnelDesk.Core.Forwarding;

public sealed record LoopGuardDecision(bool Allowed, string Reason)
{
    public static LoopGuardDecision Allow() => new(true, "Target is not one of TunnelDesk's listener endpoints.");
    public static LoopGuardDecision Reject(string reason) => new(false, reason);
}

public sealed class LoopGuard
{
    private readonly Func<IEnumerable<IPEndPoint>> _listeners;
    private readonly Action<TunnelLogEntry>? _log;

    public LoopGuard(Func<IEnumerable<IPEndPoint>> listeners, Action<TunnelLogEntry>? log = null)
    {
        _listeners = listeners;
        _log = log;
    }

    public async Task<LoopGuardDecision> CheckAsync(string host, int port, CancellationToken cancellationToken = default)
    {
        IPAddress[] addresses;
        if (IPAddress.TryParse(host, out IPAddress? parsed))
        {
            addresses = [parsed];
        }
        else
        {
            try
            {
                addresses = await Dns.GetHostAddressesAsync(host, cancellationToken)
                    .WaitAsync(TimeSpan.FromSeconds(2), cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception)
            {
                // A hostname that cannot be resolved right now cannot be one of our listeners.
                return LoopGuardDecision.Allow();
            }
        }

        var listeners = _listeners().ToArray();
        foreach (var listener in listeners.Where(l => l.Port == port))
        {
            foreach (var address in addresses)
            {
                if (IsSameEndpoint(listener.Address, address))
                {
                    string reason = $"Rejected forwarding loop to {host}:{port}; target resolves to listener {listener}.";
                    _log?.Invoke(TunnelLogEntry.Create(TunnelLogSeverity.Warning, reason));
                    return LoopGuardDecision.Reject(reason);
                }
            }
        }

        return LoopGuardDecision.Allow();
    }

    private static bool IsSameEndpoint(IPAddress listener, IPAddress target)
    {
        if (IPAddress.IsLoopback(listener) && IPAddress.IsLoopback(target)) return true;
        if (listener.Equals(IPAddress.Any) || listener.Equals(IPAddress.IPv6Any)) return IsLocal(target);
        return listener.Equals(target) || listener.MapToIPv6().Equals(target.MapToIPv6());
    }

    private static bool IsLocal(IPAddress address)
    {
        if (IPAddress.IsLoopback(address)) return true;
        try
        {
            return Dns.GetHostAddresses(Dns.GetHostName()).Any(a => a.Equals(address) || a.MapToIPv6().Equals(address.MapToIPv6()));
        }
        catch
        {
            return false;
        }
    }
}
