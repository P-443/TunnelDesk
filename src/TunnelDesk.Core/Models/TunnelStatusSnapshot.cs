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
    string? LastError);
