using System.Security.Cryptography;
using System.Text;

namespace TunnelDesk.Core.Security;

public static class CredentialGenerator
{
    private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789";

    public static TunnelCredentials Create(int passwordLength = 24)
    {
        if (passwordLength < 16)
        {
            throw new ArgumentOutOfRangeException(nameof(passwordLength), "Password length must be at least 16 characters.");
        }

        return new TunnelCredentials("tunneldesk", CreateToken(passwordLength));
    }

    public static string CreateToken(int length)
    {
        if (length <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(length));
        }

        var builder = new StringBuilder(length);
        var limit = byte.MaxValue - (byte.MaxValue + 1) % Alphabet.Length;
        Span<byte> one = stackalloc byte[1];
        while (builder.Length < length)
        {
            RandomNumberGenerator.Fill(one);
            if (one[0] > limit)
            {
                continue;
            }

            builder.Append(Alphabet[one[0] % Alphabet.Length]);
        }

        return builder.ToString();
    }
}

public sealed record TunnelCredentials(string Username, string Password);
