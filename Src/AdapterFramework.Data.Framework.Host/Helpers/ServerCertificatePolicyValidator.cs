using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using AdapterFramework.Data.Framework.Host.Configuration;

namespace AdapterFramework.Data.Framework.Host.Helpers;

public static class ServerCertificatePolicyValidator 
{
    public static bool ValidateRuntime(X509Certificate2 certificate, HostNameSet hostNames, CertificateValidationMode validationMode, out List<string> errors)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        ArgumentNullException.ThrowIfNull(hostNames);

        errors = [];

        if (!certificate.HasPrivateKey)
        {
            errors.Add("Certificate does not have a private key.");
            return false;
        }

        if (!HasSufficientKeyStrength(certificate))
        {
            errors.Add("Certificate does not have sufficient key strength.");
            return false;
        }

        var sanExt = certificate.Extensions.OfType<X509SubjectAlternativeNameExtension>().FirstOrDefault();

        if (sanExt == null)
        {
            errors.Add("SubjectAlternativeName extension is null.");
            return false;
        }
 
        if (!SanMatch(hostNames, sanExt.EnumerateDnsNames()))
        {
            errors.Add($"Certificate SAN does not match host names. Expected: {hostNames.ShortName} or {hostNames.FQDN}. Found: {string.Join(", ", sanExt.EnumerateDnsNames())}");
            return false;
        }

        using var chain = new X509Chain();
        chain.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1")); // serverAuth

        if (validationMode == CertificateValidationMode.AllowExpiredOrRevoked)
        {
            chain.ChainPolicy.VerificationFlags = X509VerificationFlags.IgnoreNotTimeValid;
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        }
        else
        {
            chain.ChainPolicy.VerificationFlags = X509VerificationFlags.NoFlag;
            chain.ChainPolicy.RevocationMode = X509RevocationMode.Online;
        }

        bool chainBuilt;

        try
        {
            chainBuilt = chain.Build(certificate);
        }
        catch (CryptographicException ex)
        {
            errors.Add($"Cryptographic error while building chain: {ex.Message}");
            return false;
        }

        if (!chainBuilt)
        {
            foreach (X509ChainStatus status in chain.ChainStatus)
            {
                if (status.Status != X509ChainStatusFlags.NoError)
                {
                    errors.Add($"Chain status: {status.Status} - {status.StatusInformation.Trim()}");
                }
            }

            return false;
        }

        return true;
    }

    public static bool HasSufficientKeyStrength(X509Certificate2 certificate, int minRsaBits = 2048, int minEcdsaBits = 256)
    {   
        using (var rsa = certificate.GetRSAPublicKey())
        {
            if (rsa is not null)
            {
                return rsa.KeySize >= minRsaBits;
            }   
        }

        using (var ecdsa = certificate.GetECDsaPublicKey())
        {
            if (ecdsa is not null)
            {
                return ecdsa.KeySize >= minEcdsaBits;
            }                
        }

        return false;
    }

    public static bool SanMatch(HostNameSet hostNames, IEnumerable<string> dnsNames)
    {
        ArgumentNullException.ThrowIfNull(hostNames);
        ArgumentNullException.ThrowIfNull(dnsNames);

        bool sanMatch = false;

        foreach (string dnsName in dnsNames)
        {
            if (string.Equals(dnsName, hostNames.ShortName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(dnsName, hostNames.FQDN, StringComparison.OrdinalIgnoreCase))
            {
                sanMatch = true;
                break;
            }
        }

        return sanMatch;
    }
}
