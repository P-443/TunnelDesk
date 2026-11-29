using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace TunnelDesk.Core.Configuration;

public static class BindingAddressCatalog
{
    public static IReadOnlyList<BindingAddressOption> ListUsableAddresses()
    {
        var results = new List<BindingAddressOption>
        {
            new("Loopback", IPAddress.Loopback, false),
            new("Any IPv4 interface", IPAddress.Any, true)
        };

        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (adapter.OperationalStatus != OperationalStatus.Up)
            {
                continue;
            }

            foreach (var address in adapter.GetIPProperties().UnicastAddresses)
            {
                if (address.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(address.Address))
                {
                    results.Add(new BindingAddressOption(adapter.Name, address.Address, true));
                }
            }
        }

        return results
            .GroupBy(item => item.Address)
            .Select(group => group.First())
            .OrderBy(item => item.ExposesNetwork)
            .ThenBy(item => item.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }
}

public sealed record BindingAddressOption(string DisplayName, IPAddress Address, bool ExposesNetwork);
