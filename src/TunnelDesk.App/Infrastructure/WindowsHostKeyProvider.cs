using System.IO;
using System.Security.Cryptography;
using TunnelDesk.Core.Security;

namespace TunnelDesk.App.Infrastructure;

public sealed class WindowsHostKeyProvider : IHostKeyProvider
{
    private readonly string _path;

    public WindowsHostKeyProvider()
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TunnelDesk");
        Directory.CreateDirectory(root);
        _path = Path.Combine(root, "hostkey.pk8");
    }

    public RSA LoadOrCreate()
    {
        if (File.Exists(_path))
        {
            try
            {
                var rsa = RSA.Create();
                rsa.ImportPkcs8PrivateKey(Unprotect(File.ReadAllBytes(_path)), out _);
                return rsa;
            }
            catch (CryptographicException ex)
            {
                throw new InvalidOperationException($"The TunnelDesk host key is corrupt. Delete '{_path}' to regenerate it intentionally.", ex);
            }
        }

        var key = RSA.Create(3072);
        var encoded = Protect(key.ExportPkcs8PrivateKey());
        var temp = _path + ".tmp";
        File.WriteAllBytes(temp, encoded);
        File.Move(temp, _path, overwrite: true);
        return key;
    }

    private static byte[] Protect(byte[] clear)
    {
        // DPAPI is intentionally invoked via reflection so the app remains package-free and can still be built on non-Windows CI.
        if (!OperatingSystem.IsWindows())
        {
            return clear;
        }

        return InvokeProtectedData("Protect", clear);
    }

    private static byte[] Unprotect(byte[] protectedBytes)
    {
        if (!OperatingSystem.IsWindows())
        {
            return protectedBytes;
        }

        return InvokeProtectedData("Unprotect", protectedBytes);
    }

    private static byte[] InvokeProtectedData(string methodName, byte[] input)
    {
        var type = Type.GetType("System.Security.Cryptography.ProtectedData, System.Security.Cryptography.ProtectedData", throwOnError: false);
        var scope = Type.GetType("System.Security.Cryptography.DataProtectionScope, System.Security.Cryptography.ProtectedData", throwOnError: false);
        if (type is null || scope is null)
        {
            return input;
        }

        var currentUser = Enum.Parse(scope, "CurrentUser");
        var method = type.GetMethod(methodName, [typeof(byte[]), typeof(byte[]), scope])
            ?? throw new MissingMethodException(type.FullName, methodName);
        return (byte[])method.Invoke(null, [input, null, currentUser])!;
    }
}
