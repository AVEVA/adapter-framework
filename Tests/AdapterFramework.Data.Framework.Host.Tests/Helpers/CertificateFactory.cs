using System;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using AdapterFramework.Data.Framework.Host.Helpers;

namespace AdapterFramework.Data.Framework.Host.Tests.Helpers;

internal sealed class CertificateFactory
{   
    public static X509Certificate2 Create(
        string[] dnsNames,
        bool includeSan = true,     
        bool includeEku = true,
        DateTimeOffset? notBefore = null,
        DateTimeOffset? notAfter = null,
        bool includePrivateKey = true,
        int keySize = 2048,
        string ekuOid = "1.3.6.1.5.5.7.3.1" /* serverAuth */)
    {
        using var rsa = RSA.Create(keySize);
        var req = new CertificateRequest(
            "CN=" + (dnsNames.FirstOrDefault() ?? "test"),
            rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

        if (includeSan)
        {
            var san = new SubjectAlternativeNameBuilder();
            foreach (var d in dnsNames) san.AddDnsName(d);
            req.CertificateExtensions.Add(san.Build());
        }

        if (includeEku)
        {
            var oids = new OidCollection { new Oid(ekuOid) };
            req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(oids, critical: false));
        }

        var nb = notBefore ?? DateTimeOffset.UtcNow.AddDays(-1);
        var na = notAfter ?? DateTimeOffset.UtcNow.AddDays(30);

        var cert = req.CreateSelfSigned(nb, na);
        if (!includePrivateKey)
        {
            // strip key: export public-only DER and re-import
            return X509CertificateLoader.LoadCertificate(cert.Export(X509ContentType.Cert));
        }
        return cert;
    }

    public static HostNameSet HostNames(string shortName, string fqdn) => new(shortName, fqdn);
}

