namespace TunnelDesk.Core.Models;

public enum TunnelBindMode
{
    Loopback,
    AllInterfaces
}

public sealed record TunnelServerOptions
{
    public TunnelBindMode BindMode { get; init; } = TunnelBindMode.Loopback;
    public string BindAddress { get; init; } = "127.0.0.1";
    public int Port { get; init; } = 0;
    public string HostKeyPath { get; init; } = HostKeyStoreDefaults.DefaultHostKeyPath;
    public string UserName { get; init; } = "tunneldesk";
    public string Password { get; init; } = string.Empty;
}

public static class HostKeyStoreDefaults
{
    public static string DefaultHostKeyPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "TunnelDesk", "hostkey.pem");
}
