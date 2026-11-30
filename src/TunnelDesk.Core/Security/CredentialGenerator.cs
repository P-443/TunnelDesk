using System.Security.Cryptography;
using System.Text;

namespace TunnelDesk.Core.Security;

public sealed record TunnelCredential(string UserName, string Password)
{
    public string AccountUrl(string host, int port)
        => $"ssh://{UserName}:{Password}@{host}:{port}/#Local-SSH";
}

public static class CredentialGenerator
{
    private const string Alphabet = "abcdefghijkmnopqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    public static TunnelCredential Create()
    {
        return new TunnelCredential(
            $"u{RandomToken(4)}_{RandomToken(4)}",
            $"p{RandomToken(6)}");
    }

    public static string Redact(string? value) => string.IsNullOrEmpty(value) ? string.Empty : "••••••••";

    private static string RandomToken(int length)
    {
        Span<byte> bytes = stackalloc byte[length];
        RandomNumberGenerator.Fill(bytes);
        var builder = new StringBuilder(length);
        foreach (byte b in bytes) builder.Append(Alphabet[b % Alphabet.Length]);
        return builder.ToString();
    }
}
