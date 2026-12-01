using System.Security.Cryptography.X509Certificates;
using AdapterFramework.Data.Framework.Host.Configuration;
using Microsoft.Extensions.Logging;

namespace AdapterFramework.Data.Framework.Host.Helpers;

// ToDo: Implement the certificate rotation. 
public sealed class CertificateRotationState
{
    private X509Certificate2 _currentCertificate;

    public static CertificateRotationState Initialize(ServerCertificateSettings serverCertificateSettings, HostNameSet hostNames)
    {
        // Null ServerCertificateSettings dictates that a self-signed certificate will be generated and used.
        if (serverCertificateSettings == null)
        {
            // ToDo: Implement the ManagedSelfSignedCertificateStore.
            // return ManagedSelfSignedCertificateStore.GetLastKnownGoodOrCreate(hostNames);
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
