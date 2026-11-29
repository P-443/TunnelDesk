using System.Security.Cryptography;
using System.Runtime.Versioning;

namespace TunnelDesk.Core.Security;

public sealed class HostKeyStore
{
    public string Path { get; }

    public HostKeyStore(string path) => Path = path;

    public async Task<string> LoadOrCreateAsync(CancellationToken cancellationToken = default)
    {
        if (File.Exists(Path)) return await File.ReadAllTextAsync(Path, cancellationToken).ConfigureAwait(false);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        using RSA rsa = RSA.Create(3072);
        string pem = rsa.ExportRSAPrivateKeyPem();
        await File.WriteAllTextAsync(Path, pem, cancellationToken).ConfigureAwait(false);
        RestrictPermissions(Path);
        return pem;
    }

    private static void RestrictPermissions(string path)
    {
        if (OperatingSystem.IsWindows()) RestrictWindows(path);
        else File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    [SupportedOSPlatform("windows")]
    private static void RestrictWindows(string path)
    {
        var file = new FileInfo(path);
        var security = file.GetAccessControl();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        file.SetAccessControl(security);
    }
}
