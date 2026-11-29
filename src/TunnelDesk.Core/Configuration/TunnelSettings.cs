using System.Net;

namespace TunnelDesk.Core.Configuration;

public sealed record TunnelSettings(
    IPAddress BindAddress,
    int Port,
    string Username,
    string Password,
    IPAddress? OutboundSourceAddress = null,
    int MaxConnections = 32,
    int MaxChannelsPerConnection = 16)
{
    public static TunnelSettings CreateDefault(string username, string password) =>
        new(IPAddress.Loopback, 0, username, password);

    public void Validate()
    {
        ArgumentNullException.ThrowIfNull(BindAddress);
        if (Port is < 0 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(Port), "Port must be between 0 and 65535.");
        }

        if (string.IsNullOrWhiteSpace(Username))
        {
            throw new ArgumentException("Username is required.", nameof(Username));
        }

        if (string.IsNullOrWhiteSpace(Password))
        {
            throw new ArgumentException("Password is required.", nameof(Password));
        }

        if (MaxConnections <= 0 || MaxChannelsPerConnection <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxConnections), "Connection and channel limits must be positive.");
        }
    }
}
