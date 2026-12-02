using System.Security.Cryptography.X509Certificates;
using AdapterFramework.Data.Framework.Host.Configuration;

namespace AdapterFramework.Data.Framework.Host.Helpers;

// ToDo: Implement the certificate rotation. 
public sealed class CertificateRotationState
{
    private X509Certificate2 _currentCertificate;

    public static CertificateRotationState Initialize(ServerCertificateSettings serverCertificateSettings, HostNameSet hostNames)
    {
        // Null ServerCertificateSettings indicates that a self-signed certificate is used.
        if (serverCertificateSettings == null)
        {
            // ToDo: Implement the ManagedSelfSignedCertificateStore.
            // return ManagedSelfSignedCertificateStore.GetLastKnownGood(hostNames);
        }

        var state = new CertificateRotationState
        {
            _currentCertificate = ServerCertificateProvider.Resolve(serverCertificateSettings, hostNames)
        };

        return state;
    }

    public X509Certificate2 GetCurrentServerCertificate()
    {
        return _currentCertificate;
    }
}
