using System.Security.Cryptography;

namespace TunnelDesk.Core.Security;

public interface IHostKeyProvider
{
    RSA LoadOrCreate();
}
