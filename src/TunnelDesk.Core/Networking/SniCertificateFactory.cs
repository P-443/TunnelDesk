using System.Collections.Generic;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace TunnelDesk.Core.Networking;

/// <summary>
/// Creates a self-signed certificate for the exact SNI name requested by NetMod.
/// No certificate store entry or file is created; Windows keeps the private key in a
/// user key container (Schannel cannot use ephemeral keys), which is deleted on eviction.
/// </summary>
public static class SniCertificateFactory
{
    private const int MaxCachedCertificates = 64;
    private static readonly object Sync = new();
    private static readonly Dictionary<string, X509Certificate2> Cache =
        new(StringComparer.OrdinalIgnoreCase);
    private static readonly Queue<string> Order = new();

    public static X509Certificate2 GetOrCreate(string? hostName)
    {
        string host = Normalize(hostName);
        lock (Sync)
        {
            if (Cache.TryGetValue(host, out X509Certificate2? existing)) return existing;

            if (Cache.Count >= MaxCachedCertificates && Order.Count > 0)
            {
                string oldest = Order.Dequeue();
                if (Cache.Remove(oldest, out X509Certificate2? old)) Retire(old);
            }

            X509Certificate2 created = Create(host);
            Cache[host] = created;
            Order.Enqueue(host);
            return created;
        }
    }

    public static string Normalize(string? hostName)
    {
        if (string.IsNullOrWhiteSpace(hostName)) return "localhost";

        string value = hostName.Trim().Trim('.');
        if (value.Length == 0 || value.Length > 253) return "localhost";
        if (value.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || c is '/' or '\\' or ':'))
            return "localhost";
        return value;
    }

    private static X509Certificate2 Create(string host)
    {
        using RSA rsa = RSA.Create(2048);
        var request = new CertificateRequest(
            $"CN={host}", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));

        var san = new SubjectAlternativeNameBuilder();
        if (IPAddress.TryParse(host, out IPAddress? address)) san.AddIpAddress(address);
        else san.AddDnsName(host);
        request.CertificateExtensions.Add(san.Build());

        using X509Certificate2 selfSigned = request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));

        // Schannel (Windows TLS) cannot use ephemeral private keys. Round-tripping through
        // PFX with PersistKeySet gives the certificate a usable key container without
        // touching the certificate store or writing a certificate file to disk.
        byte[] pfx = selfSigned.Export(X509ContentType.Pkcs12, "tunneldesk");
        return new X509Certificate2(
            pfx, "tunneldesk", X509KeyStorageFlags.PersistKeySet | X509KeyStorageFlags.Exportable);
    }

    private static void Retire(X509Certificate2 certificate)
    {
        RSA? key = null;
        try
        {
            key = certificate.GetRSAPrivateKey();
            if (key is RSACng cng) cng.Key.Delete();
        }
        catch
        {
            // Best-effort cleanup; a stale key container is harmless.
        }
        finally
        {
            key?.Dispose();
            certificate.Dispose();
        }
    }
}
