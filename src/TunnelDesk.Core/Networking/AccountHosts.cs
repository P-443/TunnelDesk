using System.Net;
using System.Net.Sockets;

namespace TunnelDesk.Core.Networking;

public sealed record AccountHost(string Display, string Address)
{
    public AddressFamily Family => IPAddress.Parse(Address).AddressFamily;
}

public static class AccountHosts
{
    public static IReadOnlyList<AccountHost> List()
    {
        var hosts = new List<AccountHost>
        {
            new("This device — 127.0.0.1", "127.0.0.1")
        };

        try
        {
            foreach (var address in Dns.GetHostAddresses(Dns.GetHostName())
                         .Where(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a))
                         .Select(a => a.ToString())
                         .Distinct()
                         .OrderBy(a => a))
            {
                hosts.Add(new AccountHost($"Network — {address}", address));
            }
        }
        catch (SocketException)
        {
            // Loopback is enough for same-machine NetMod; LAN hosts are optional.
        }

        return hosts;
    }
}
