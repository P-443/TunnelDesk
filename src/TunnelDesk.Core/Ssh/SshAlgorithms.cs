namespace TunnelDesk.Core.Ssh;

public static class SshAlgorithms
{
    public static readonly string[] KeyExchange = ["ecdh-sha2-nistp256"];
    public static readonly string[] HostKey = ["rsa-sha2-256"];
    public static readonly string[] Encryption = ["aes256-ctr"];
    public static readonly string[] Mac = ["hmac-sha2-256"];
    public static readonly string[] Compression = ["none"];
}
