// Copyright 2018-2026 AVEVA Group Limited
//
// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
//    http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.
// SPDX-License-Identifier: Apache-2.0
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using AdapterFramework.Data.Framework.Host.Configuration;

namespace AdapterFramework.Data.Framework.Host.Helpers;

internal static class ServerCertificatePolicyValidator 
{
    public static bool ValidateRuntime(X509Certificate2 certificate, HostNameSet hostNames, CertificateValidationMode validationMode, out List<string> errors, out List<string> warnings, bool allowUntrustedRoot = false)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        ArgumentNullException.ThrowIfNull(hostNames);

        errors = [];
        warnings = [];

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

        if (!CanUsePrivateKey(certificate))
        {
            errors.Add("Certificate private key exists but cannot be used by this process.");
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

        if (validationMode == CertificateValidationMode.AllowExpiredAndRevoked)
        {
            warnings.Add("Certificate validation mode is set to allow expired and revoked certificates.");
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

            if (allowUntrustedRoot &&
                chain.ChainStatus.Length == 1 &&
                chain.ChainStatus.First().Status == X509ChainStatusFlags.UntrustedRoot)
            {
                errors.Clear();
                warnings.Add("Certificate chain has an untrusted root.");
                return true;
            };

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
        string shortName = hostNames.ShortName;
        string fqdn = hostNames.FQDN;

        foreach (string dnsName in dnsNames)
        {
            if (string.Equals(dnsName, shortName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (dnsName.StartsWith("*.", StringComparison.Ordinal))
            {
                if (string.Equals(dnsName.Substring("*.".Length), fqdn.Substring(fqdn.IndexOf('.', StringComparison.Ordinal) + 1), StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            else if (string.Equals(dnsName, fqdn, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return sanMatch;
    }

    private static bool CanUsePrivateKey(X509Certificate2 certificate)
    {   
        try
        {
            using var rsa = certificate.GetRSAPrivateKey();
            if (rsa is not null)
            {
                var data = new byte[] { 0x01 };
                var sig = rsa.SignData(data, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                return rsa.VerifyData(data, sig, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            }

            using var ecdsa = certificate.GetECDsaPrivateKey();
            if (ecdsa is not null)
            {
                var data = new byte[] { 0x01 };
                var sig = ecdsa.SignData(data, HashAlgorithmName.SHA256);
                return ecdsa.VerifyData(data, sig, HashAlgorithmName.SHA256);
            }

            return false;
        }
        catch
        {           
            return false;
        }
    }
}
