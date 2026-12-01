using TunnelDesk.Core.Networking;

namespace TunnelDesk.Core.Models;

public enum TunnelBindMode
{
    Loopback,
    AllInterfaces
}

public sealed record TunnelServerOptions
{
    public TunnelBindMode BindMode { get; init; } = TunnelBindMode.AllInterfaces;
    public string BindAddress { get; init; } = TunnelEndpoint.BindAddress;
    public int Port { get; init; } = TunnelEndpoint.Port;
    public string HostKeyPath { get; init; } = HostKeyStoreDefaults.DefaultHostKeyPath;
    public string UserName { get; init; } = "tunneldesk";
    public string Password { get; init; } = string.Empty;
    public int UdpGatewayPort { get; init; } = UdpGatewayService.DefaultPort;
    public string? DnsServer { get; init; }
    public string? OutboundInterfaceName { get; init; }
}

public static class HostKeyStoreDefaults
{
    public static string DefaultHostKeyPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "TunnelDesk", "hostkey.pem");
}
