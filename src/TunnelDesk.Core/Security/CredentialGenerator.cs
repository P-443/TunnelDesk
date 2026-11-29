using System.Security.Cryptography;
using System.Text;

namespace TunnelDesk.Core.Security;

public sealed record TunnelCredential(string UserName, string Password);

public static class CredentialGenerator
{
    private const string Alphabet = "abcdefghijkmnopqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    public static TunnelCredential Create(string userName = "tunneldesk", int passwordLength = 24)
    {
        if (passwordLength < 16) throw new ArgumentOutOfRangeException(nameof(passwordLength), "Use at least 16 characters.");
        Span<byte> bytes = stackalloc byte[passwordLength];
        RandomNumberGenerator.Fill(bytes);
        var builder = new StringBuilder(passwordLength);
        foreach (byte b in bytes) builder.Append(Alphabet[b % Alphabet.Length]);
        return new TunnelCredential(userName, builder.ToString());
    }

    public static string Redact(string? value) => string.IsNullOrEmpty(value) ? string.Empty : "••••••••";
}
