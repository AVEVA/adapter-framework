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
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using AdapterFramework.Data.Framework.Host.Configuration;

namespace AdapterFramework.Data.Framework.Host.Https;

internal sealed class HttpsServerCertificateLoader
{
    [SuppressMessage(
        "Reliability",
        "CA2000:Dispose objects before losing scope",
        Justification = "Certificate ownership is transferred via HttpsServerCertificateLoadResult when validation succeeds.")]
    public static HttpsServerCertificateLoadResult TryLoad(HttpsServerCertificateConfiguration configuration, DateTime utcNow)
    {
        if (configuration is null)
        {
            return new HttpsServerCertificateLoadResult(false, null, "ConfigurationMissing", []);
        }

        X509Certificate2 certificate = null;
        try
        {
            switch (configuration.SelectionMode)
            {
                case HttpsCertificateSelectionMode.StoreThumbprint:
                    certificate = LoadByThumbprint(configuration);
                    break;
                case HttpsCertificateSelectionMode.FilePath:
                    certificate = LoadByFile(configuration);
                    break;
                default:
                    return new HttpsServerCertificateLoadResult(false, null, $"UnsupportedSelector:{configuration.SelectionMode}", []);
            }

            var validationResult = HttpsServerCertificateValidator.Validate(configuration, certificate, utcNow);
            if (!validationResult.IsSuccess)
            {
                certificate?.Dispose();
                certificate = null;
            }

            return validationResult;
        }
        catch (Exception ex)
        {
            certificate?.Dispose();
            var failingCheck = configuration.SelectionMode == HttpsCertificateSelectionMode.FilePath
                              && string.IsNullOrWhiteSpace(configuration.KeyPath)
                              && (string.IsNullOrWhiteSpace(configuration.Password) || IsPasswordError(ex))
                ? "PasswordMissingOrInvalid"
                : $"CertificateLoadException:{ex.GetType().Name}";

            return new HttpsServerCertificateLoadResult(false, null, failingCheck, []);
        }
    }

    private static X509Certificate2 LoadByThumbprint(HttpsServerCertificateConfiguration configuration)
    {
        if (string.IsNullOrWhiteSpace(configuration.Thumbprint))
        {
            return null;
        }

        if (!Enum.TryParse(configuration.StoreName, ignoreCase: true, out StoreName storeName))
        {
            storeName = StoreName.My;
        }

        if (!Enum.TryParse(configuration.StoreLocation, ignoreCase: true, out StoreLocation storeLocation))
        {
            storeLocation = StoreLocation.LocalMachine;
        }

        using var store = new X509Store(storeName, storeLocation);
        store.Open(OpenFlags.ReadOnly);

        var sanitizedThumbprint = configuration.Thumbprint.Replace(" ", string.Empty, StringComparison.InvariantCulture);
        var matchingCertificate = store.Certificates
            .OfType<X509Certificate2>()
            .FirstOrDefault(candidate =>
                string.Equals(candidate.Thumbprint?.Replace(" ", string.Empty, StringComparison.InvariantCulture), sanitizedThumbprint,
                    StringComparison.InvariantCultureIgnoreCase));

        if (matchingCertificate is null)
        {
            return null;
        }

        try
        {
            return new X509Certificate2(matchingCertificate.Export(X509ContentType.Pfx));
        }
        catch (CryptographicException)
        {
            return matchingCertificate;
        }
    }

    private static X509Certificate2 LoadByFile(HttpsServerCertificateConfiguration configuration)
    {
        if (string.IsNullOrWhiteSpace(configuration.Path) || !File.Exists(configuration.Path))
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(configuration.KeyPath))
        {
            if (!File.Exists(configuration.KeyPath))
            {
                return null;
            }

            return X509Certificate2.CreateFromPemFile(configuration.Path, configuration.KeyPath);
        }

        var storageFlags = OperatingSystem.IsWindows()
            ? X509KeyStorageFlags.MachineKeySet | X509KeyStorageFlags.Exportable
            : X509KeyStorageFlags.EphemeralKeySet | X509KeyStorageFlags.Exportable;

        try
        {
            return new X509Certificate2(configuration.Path, configuration.Password, storageFlags);
        }
        catch (CryptographicException) when (!OperatingSystem.IsWindows())
        {
            return new X509Certificate2(configuration.Path, configuration.Password);
        }
    }

    private static bool IsPasswordError(Exception exception)
    {
        return exception is CryptographicException;
    }
}
