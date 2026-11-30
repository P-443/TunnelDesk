using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace TunnelDesk.Core.Networking;

public sealed record OutboundInterface(string Name, string IPv4, string DnsServer, int InterfaceIndex = 0)
{
    public IPAddress? LocalAddress => IPAddress.TryParse(IPv4, out IPAddress? address) ? address : null;
    public string Description => string.IsNullOrEmpty(IPv4) ? Name : $"{Name} ({IPv4})";
}

/// <summary>
/// Describes the physical interface TunnelDesk should use for outbound connections.
/// A local VPN client is never selected while a real network adapter is available,
/// so tunneled traffic cannot be routed back into the SSH listener.
/// </summary>
public static class OutboundRouting
{
    private static readonly string[] VirtualMarkers =
    [
        "tap", "wintun", "wireguard", "openvpn", "vpn", "virtual", "vmware", "hyper-v",
        "vethernet", "tailscale", "zerotier", "npcap", "loopback", "bluetooth", "ras "
    ];

    public static OutboundInterface Detect()
    {
        try
        {
            var candidates = new List<(NetworkInterface Nic, int Score)>();
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up ||
                    nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                {
                    continue;
                }

                IPInterfaceProperties properties = nic.GetIPProperties();
                string? ipv4 = properties.UnicastAddresses
                    .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork &&
                                !IPAddress.IsLoopback(a.Address))
                    .Select(a => a.Address.ToString())
                    .FirstOrDefault();
                if (string.IsNullOrEmpty(ipv4)) continue;

                int score = properties.GatewayAddresses.Count > 0 ? 100 : 0;
                if (!IsVirtual(nic)) score += 40;
                if (nic.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211)
                {
                    score += 20;
                }

                candidates.Add((nic, score));
            }

            var chosen = candidates.OrderByDescending(c => c.Score).FirstOrDefault();
            if (chosen.Nic is null) return new OutboundInterface("automatic", string.Empty, "1.1.1.1");

            string dns = chosen.Nic.GetIPProperties().DnsAddresses
                .Where(a => a.AddressFamily == AddressFamily.InterNetwork)
                .Select(a => a.ToString())
                .FirstOrDefault() ?? "1.1.1.1";

            return new OutboundInterface(
                chosen.Nic.Name, FirstIPv4(chosen.Nic), dns, InterfaceIndex(chosen.Nic));
        }
        catch (NetworkInformationException) { }
        catch (InvalidOperationException) { }

        return new OutboundInterface("automatic", string.Empty, "1.1.1.1");
    }

    public static bool IsVirtual(NetworkInterface nic)
    {
        string text = $"{nic.Name} {nic.Description}";
        return VirtualMarkers.Any(marker => text.Contains(marker, StringComparison.OrdinalIgnoreCase));
    }

    private static string FirstIPv4(NetworkInterface nic) => nic.GetIPProperties().UnicastAddresses
        .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a.Address))
        .Select(a => a.Address.ToString())
        .FirstOrDefault() ?? string.Empty;

    private static int InterfaceIndex(NetworkInterface nic)
    {
        try { return nic.GetIPProperties().GetIPv4Properties()?.Index ?? 0; }
        catch (NetworkInformationException) { return 0; }
    }
}

/// <summary>
/// Pins a socket to the physical adapter. Windows route metrics can point a default route
/// at a local VPN adapter; IP_UNICAST_IF overrides that choice for this socket only.
/// </summary>
public static class SocketEgress
{
    private const int UnicastInterfaceOption = 31;

    public static void Pin(Socket socket, int interfaceIndex)
    {
        if (interfaceIndex <= 0) return;

        try
        {
            if (socket.AddressFamily == AddressFamily.InterNetwork)
            {
                // IPv4 expects the interface index in network byte order.
                socket.SetSocketOption(
                    SocketOptionLevel.IP,
                    (SocketOptionName)UnicastInterfaceOption,
                    IPAddress.HostToNetworkOrder(interfaceIndex));
            }
            else if (socket.AddressFamily == AddressFamily.InterNetworkV6)
            {
                // IPv6 expects the interface index in host byte order.
                socket.SetSocketOption(
                    SocketOptionLevel.IPv6,
                    (SocketOptionName)UnicastInterfaceOption,
                    interfaceIndex);
            }
        }
        catch (SocketException) { }
        catch (ObjectDisposedException) { }
    }
}
