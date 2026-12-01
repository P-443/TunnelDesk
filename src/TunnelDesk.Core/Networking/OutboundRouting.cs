using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace TunnelDesk.Core.Networking;

public sealed record OutboundInterface(string Name, string IPv4, string DnsServer, int InterfaceIndex = 0)
{
    public static OutboundInterface Automatic { get; } = new("automatic", string.Empty, "1.1.1.1");

    public bool IsAutomatic => string.IsNullOrWhiteSpace(IPv4) &&
                               Name.Equals("automatic", StringComparison.OrdinalIgnoreCase);
    public IPAddress? LocalAddress => IPAddress.TryParse(IPv4, out IPAddress? address) ? address : null;
    public string Description => string.IsNullOrEmpty(IPv4) ? Name : $"{Name} ({IPv4})";
}

/// <summary>
/// Picks the physical internet interface for outbound SSH forwarding. Virtual VPN/TUN
/// adapters are excluded from auto-detection so same-machine VPN clients (NetMod, Wintun,
/// TAP, WireGuard, etc.) cannot trap TunnelDesk's own traffic.
/// </summary>
public static class OutboundRouting
{
    public const string AutoName = "automatic";

    private static readonly string[] VirtualMarkers =
    [
        "tap", "wintun", "wireguard", "openvpn", "vpn", "virtual", "vmware", "hyper-v",
        "vethernet", "tailscale", "zerotier", "npcap", "loopback", "bluetooth", "ras ",
        "netmod", "radmin", "hamachi", "cloudflare", "psiphon", "softether"
    ];

    public static OutboundInterface Detect(string? preferredName = null)
    {
        IReadOnlyList<OutboundInterface> interfaces = ListInterfaces(includeVirtual: true);
        if (!string.IsNullOrWhiteSpace(preferredName) &&
            !preferredName.Equals(AutoName, StringComparison.OrdinalIgnoreCase))
        {
            OutboundInterface? selected = interfaces.FirstOrDefault(i =>
                i.Name.Equals(preferredName, StringComparison.OrdinalIgnoreCase));
            if (selected is not null) return selected;
        }

        return interfaces.FirstOrDefault(i => !IsVirtualName(i.Name)) ?? OutboundInterface.Automatic;
    }

    public static IReadOnlyList<OutboundInterface> ListInterfaces(bool includeVirtual = false)
    {
        var result = new List<(OutboundInterface Interface, int Score, bool Virtual)>();
        try
        {
            foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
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

                bool virtualNic = IsVirtual(nic);
                if (!includeVirtual && virtualNic) continue;

                bool hasGateway = properties.GatewayAddresses.Any(g =>
                    g.Address is not null &&
                    !g.Address.Equals(IPAddress.Any) &&
                    !g.Address.Equals(IPAddress.None));
                int score = 0;
                if (hasGateway) score += 1000;
                if (!virtualNic) score += 500;
                if (nic.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211)
                {
                    score += 100;
                }

                score += GatewayPreference(properties);

                string dns = properties.DnsAddresses
                    .Where(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a))
                    .Select(a => a.ToString())
                    .FirstOrDefault() ?? "1.1.1.1";
                int index = InterfaceIndex(properties);
                result.Add((new OutboundInterface(nic.Name, ipv4, dns, index), score, virtualNic));
            }
        }
        catch (NetworkInformationException) { }
        catch (InvalidOperationException) { }

        return result
            .OrderByDescending(i => i.Score)
            .ThenBy(i => i.Interface.Name, StringComparer.OrdinalIgnoreCase)
            .Select(i => i.Interface)
            .ToArray();
    }

    public static bool IsVirtual(NetworkInterface nic)
    {
        string text = $"{nic.Name} {nic.Description}";
        return VirtualMarkers.Any(marker => text.Contains(marker, StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsVirtualName(string name)
        => VirtualMarkers.Any(marker => name.Contains(marker, StringComparison.OrdinalIgnoreCase));

    private static int InterfaceIndex(IPInterfaceProperties properties)
    {
        try { return properties.GetIPv4Properties()?.Index ?? 0; }
        catch (NetworkInformationException) { return 0; }
    }

    private static int GatewayPreference(IPInterfaceProperties properties)
    {
        // IPv4InterfaceProperties.Metric is not exposed in this target framework.
        // Prefer real default gateways; the default gateway gets a small extra bump.
        int score = 0;
        foreach (GatewayIPAddressInformation gateway in properties.GatewayAddresses)
        {
            if (gateway.Address is null || gateway.Address.Equals(IPAddress.Any) ||
                gateway.Address.Equals(IPAddress.None))
            {
                continue;
            }

            score = Math.Max(score, gateway.Address.Equals(IPAddress.Any) ? 40 : 60);
            if (gateway.Address.ToString() != "0.0.0.0") score = Math.Max(score, 80);
        }

        return score;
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
