using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace TunnelDesk.Core.Networking;

public sealed record OutboundInterface(string Name, string IPv4, string DnsServer)
{
    public string Description => string.IsNullOrEmpty(IPv4) ? Name : $"{Name} ({IPv4})";
}

/// <summary>
/// Describes the interface Windows will use for outbound connections. TunnelDesk never
/// binds a manual interface: UDP sockets use Any:0 and TCP connects use the OS route table.
/// </summary>
public static class OutboundRouting
{
    public static OutboundInterface Detect()
    {
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces()
                         .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                                     n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                         .OrderByDescending(n => n.GetIPProperties().GatewayAddresses.Count))
            {
                string? ipv4 = nic.GetIPProperties().UnicastAddresses
                    .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork &&
                                !IPAddress.IsLoopback(a.Address))
                    .Select(a => a.Address.ToString())
                    .FirstOrDefault();
                if (string.IsNullOrEmpty(ipv4)) continue;

                string dns = nic.GetIPProperties().DnsAddresses
                    .Where(a => a.AddressFamily == AddressFamily.InterNetwork)
                    .Select(a => a.ToString())
                    .FirstOrDefault() ?? "1.1.1.1";

                return new OutboundInterface(nic.Name, ipv4, dns);
            }
        }
        catch (NetworkInformationException) { }
        catch (InvalidOperationException) { }

        return new OutboundInterface("automatic", string.Empty, "1.1.1.1");
    }
}
