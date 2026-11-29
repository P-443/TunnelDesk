using System.Security.Cryptography;
using TunnelDesk.Core.Security;

namespace TunnelDesk.Core.Ssh;

public sealed class InMemoryHostKeyProvider : IHostKeyProvider
{
    private readonly RSA _key = RSA.Create(3072);

    public RSA LoadOrCreate()
    {
        var copy = RSA.Create();
        copy.ImportParameters(_key.ExportParameters(true));
        return copy;
    }
}
