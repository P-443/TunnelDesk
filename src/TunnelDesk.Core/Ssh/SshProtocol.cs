namespace TunnelDesk.Core.Ssh;

public static class SshProtocol
{
    public const string ServerIdentification = "SSH-2.0-TunnelDesk_1.0";
    public const int MaxLineLength = 8192;
    public const int MaxPayloadLength = 1024 * 1024;
}
