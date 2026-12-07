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

namespace AdapterFramework.Data.Framework.Host.Https;

internal sealed class HttpsServerCertificateValidator
{
    private static readonly byte[] SigningProbe = [1, 2, 3, 4, 5, 6, 7, 8];

    public static HttpsServerCertificateLoadResult Validate(HttpsServerCertificateConfiguration configuration, X509Certificate2 certificate, DateTime utcNow)
    {
        if (certificate is null)
        {
            return new HttpsServerCertificateLoadResult(false, null, "CertificateNotFound", []);
        }

        if (!CanSignAndVerify(certificate, out var keyError))
        {
            return new HttpsServerCertificateLoadResult(false, certificate, keyError, []);
        }

        if (configuration.ValidationMode == HttpsServerCertificateValidationMode.Strict)
        {
            if (utcNow < certificate.NotBefore.ToUniversalTime())
            {
                return new HttpsServerCertificateLoadResult(false, certificate, "NotYetValid", []);
            }

            if (utcNow > certificate.NotAfter.ToUniversalTime())
            {
                return new HttpsServerCertificateLoadResult(false, certificate, "Expired", []);
            }

            if (!HasStrictRevocationStatus(certificate, out var revocationError))
            {
                return new HttpsServerCertificateLoadResult(false, certificate, revocationError, []);
            }

            return new HttpsServerCertificateLoadResult(true, certificate, null, []);
        }

        var warnings = new List<string>();
        if (utcNow > certificate.NotAfter.ToUniversalTime())
        {
            warnings.Add("Expired");
        }

        if (utcNow < certificate.NotBefore.ToUniversalTime())
        {
            warnings.Add("NotYetValid");
        }

        return new HttpsServerCertificateLoadResult(true, certificate, null, warnings);
    }

    private static bool HasStrictRevocationStatus(X509Certificate2 certificate, out string error)
    {
        using var chain = new X509Chain();
        chain.ChainPolicy.RevocationMode = X509RevocationMode.Online;
        chain.ChainPolicy.RevocationFlag = X509RevocationFlag.EndCertificateOnly;
        chain.ChainPolicy.VerificationFlags = X509VerificationFlags.NoFlag;

        chain.Build(certificate);

        if (chain.ChainStatus.Any(status => status.Status == X509ChainStatusFlags.Revoked))
        {
            error = "Revoked";
            return false;
        }

        if (chain.ChainStatus.Any(status => status.Status == X509ChainStatusFlags.RevocationStatusUnknown || status.Status == X509ChainStatusFlags.OfflineRevocation))
        {
            error = "RevocationStatusUnknown";
            return false;
        }

        if (chain.ChainStatus.Any(status => status.Status == X509ChainStatusFlags.NotTimeValid))
        {
            error = "Expired";
            return false;
        }

        error = null;
        return true;
    }

    private static bool CanSignAndVerify(X509Certificate2 certificate, out string error)
    {
        try
        {
            using var rsaPrivate = certificate.GetRSAPrivateKey();
            using var rsaPublic = certificate.GetRSAPublicKey();
            if (rsaPrivate != null && rsaPublic != null)
            {
                var signature = rsaPrivate.SignData(SigningProbe, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                if (!rsaPublic.VerifyData(SigningProbe, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
                {
                    error = "PrivateKeySignCheckFailed";
                    return false;
                }

                error = null;
                return true;
            }

            using var ecdsaPrivate = certificate.GetECDsaPrivateKey();
            using var ecdsaPublic = certificate.GetECDsaPublicKey();
            if (ecdsaPrivate != null && ecdsaPublic != null)
            {
                var signature = ecdsaPrivate.SignData(SigningProbe, HashAlgorithmName.SHA256);
                if (!ecdsaPublic.VerifyData(SigningProbe, signature, HashAlgorithmName.SHA256))
                {
                    error = "PrivateKeySignCheckFailed";
                    return false;
                }

                error = null;
                return true;
            }

            error = "NoSupportedPrivateKeyAlgorithm";
            return false;
        }
        catch (Exception ex)
        {
            error = $"PrivateKeySignCheckFailed:{ex.GetType().Name}";
            return false;
        }
    }
}
