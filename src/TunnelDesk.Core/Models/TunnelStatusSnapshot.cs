namespace TunnelDesk.Core.Models;

public sealed record TunnelStatusSnapshot(
    bool IsRunning,
    string BindAddress,
    int Port,
    string UserName,
    int ActiveTunnelCount,
    long BytesReceived,
    long BytesSent,
    int ErrorCount,
    string? LastError,
    bool UdpGatewayActive = false,
    int UdpGatewayPort = 0,
    long UdpPacketsUp = 0,
    long UdpPacketsDown = 0,
    int TlsSessions = 0);
