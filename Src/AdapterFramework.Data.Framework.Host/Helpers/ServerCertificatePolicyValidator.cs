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
    public static bool ValidateRuntime(X509Certificate2 certificate, HostNameSet hostNames, CertificateValidationMode validationMode, out List<string> errors, out List<string> warnings, bool allowUntrustedRoot = false, X509Certificate2Collection intermediates = null)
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

        if (!CanUsePrivateKey(certificate, out string error))
        {
            errors.Add($"Certificate private key exists but cannot be used by this process. {error}");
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

        var keyUsage = certificate.Extensions.OfType<X509KeyUsageExtension>().FirstOrDefault();
        if (keyUsage is not null && !keyUsage.KeyUsages.HasFlag(X509KeyUsageFlags.DigitalSignature))
        {
            errors.Add($"Certificate key usage '{keyUsage.KeyUsages}' doesn't include DigitalSignature, which TLS requires.");
            return false;
        }

        if (!certificate.Extensions.OfType<X509EnhancedKeyUsageExtension>().Any())
        {
            warnings.Add("Certificate has no Extended Key Usage extension; it is accepted for server authentication. Prefer a certificate with the Server Authentication (1.3.6.1.5.5.7.3.1) EKU.");
        }
                
        using var chain = new X509Chain();
        chain.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1")); // serverAuth

        if (intermediates is not null && intermediates.Count > 0)
        {
            chain.ChainPolicy.ExtraStore.AddRange(intermediates);
        }

        if (validationMode == CertificateValidationMode.AllowExpiredAndRevoked)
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

        if (chainBuilt)
        {
            if (validationMode == CertificateValidationMode.AllowExpiredAndRevoked)
            {
                LogWarningsForAllowExpiredAndRevoked(chain, certificate, warnings);
            }            

            return true;
        }
        else  
        {
            foreach (X509ChainStatus status in chain.ChainStatus)
            {
                if (status.Status != X509ChainStatusFlags.NoError && status.Status != X509ChainStatusFlags.UntrustedRoot)
                {
                    errors.Add(status.Status == X509ChainStatusFlags.NotValidForUsage
                        ? "Certificate isn't valid for server authentication: its Extended Key Usage doesn't include Server Authentication (1.3.6.1.5.5.7.3.1)."
                        : $"Chain status: {status.Status} - {status.StatusInformation.Trim()}");
                }
            }

            // Add UntrustedRoot error last.
            var untrustedRootStatus = chain.ChainStatus.FirstOrDefault(s => s.Status == X509ChainStatusFlags.UntrustedRoot);
            if (untrustedRootStatus.Status == X509ChainStatusFlags.UntrustedRoot)
            {
                errors.Add($"Chain status: {untrustedRootStatus.Status} - {untrustedRootStatus.StatusInformation.Trim()}");
            }

            bool returnTrue = false;
            bool partialChain = false;
            bool untrustedRoot = false;

            if (chain.ChainStatus.Length == 1 &&
                chain.ChainStatus.First().Status == X509ChainStatusFlags.PartialChain)            
            {
                partialChain = true;
                returnTrue = true;  // Allow partial chain
            }

            if (allowUntrustedRoot)
            {
                if (chain.ChainStatus.Length == 1 &&
                    chain.ChainStatus.First().Status == X509ChainStatusFlags.UntrustedRoot)
                {
                    untrustedRoot = true;
                    returnTrue = true;
                }
                else if (validationMode == CertificateValidationMode.AllowExpiredAndRevoked)
                {
                    LogWarningsForAllowExpiredAndRevoked(chain, certificate, warnings);

                    var statusOtherThanNotTimeValidOrRevoked = chain.ChainStatus.Where(s => s.Status != X509ChainStatusFlags.Revoked && s.Status != X509ChainStatusFlags.NotTimeValid).ToList();

                    if (statusOtherThanNotTimeValidOrRevoked.Count == 1 &&
                        statusOtherThanNotTimeValidOrRevoked.First().Status == X509ChainStatusFlags.UntrustedRoot)
                    {
                        untrustedRoot = true;
                        returnTrue = true;
                    }

                    if (statusOtherThanNotTimeValidOrRevoked.Count == 1 &&
                        statusOtherThanNotTimeValidOrRevoked.First().Status == X509ChainStatusFlags.PartialChain)
                    {
                        partialChain = true;
                        returnTrue = true;
                    }
                }

                if (returnTrue)
                {
                    errors.Clear();

                    if (untrustedRoot)
                    {
                        warnings.Add($"Chain status: {X509ChainStatusFlags.UntrustedRoot}. Certificate chain has an untrusted root.");
                    }                                   

                    if (partialChain)
                    {
                        warnings.Add($"Chain status: {X509ChainStatusFlags.PartialChain}. Certificate has a partial chain.");
                    }

                    return true;
                }
            }

            return false;
        }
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
                if (string.Equals(dnsName.Substring("*.".Length), fqdn?.Substring(fqdn.IndexOf('.', StringComparison.Ordinal) + 1), StringComparison.OrdinalIgnoreCase))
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

    private static bool CanUsePrivateKey(X509Certificate2 certificate, out string error)
    {
        error = null;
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
        catch (Exception e)
        {
            error = e.Message;
            return false;       
        }
    }

    private static void LogWarningsForAllowExpiredAndRevoked(X509Chain chain, X509Certificate2 certificate, List<string> warnings)
    {
        if (chain.ChainStatus.Any(s => s.Status == X509ChainStatusFlags.NotTimeValid || s.Status == X509ChainStatusFlags.Revoked))
        {
            warnings.Add("Certificate validation mode is set to allow expired and revoked certificates.");

            if (chain.ChainStatus.Any(s => s.Status == X509ChainStatusFlags.NotTimeValid))
            {
                warnings.Add($"Chain status: {X509ChainStatusFlags.NotTimeValid}. The certificate is not within its validity period. NotAfter: {certificate.NotAfter}, NotBefore: {certificate.NotBefore}");
            }
        }
    }
}
