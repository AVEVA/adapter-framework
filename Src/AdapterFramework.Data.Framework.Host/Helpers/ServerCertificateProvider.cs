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
using System.Security.Cryptography.X509Certificates;
using System.Text;
using AdapterFramework.Data.Framework.Host.Configuration;
using Microsoft.Extensions.Logging;

namespace AdapterFramework.Data.Framework.Host.Helpers;

internal static class ServerCertificateProvider
{
    public static X509Certificate2 Resolve(ServerCertificateSettings settings, HostNameSet hostNames, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(hostNames);

        X509Certificate2 customerCert = settings.SelectionMode switch
        {
            CertificateSelectionMode.Path =>
              CreateFromPem(settings.Path, settings.KeyPath),
            CertificateSelectionMode.Store =>
              FindInStore(settings.StoreName, settings.StoreLocation, settings.Thumbprint),
            _ => throw new ArgumentOutOfRangeException(nameof(settings), settings.SelectionMode, "Unknown server certificate selection mode")
        };

        try
        {
            if (customerCert is not null)
            {                
                if (ServerCertificatePolicyValidator.ValidateRuntime(customerCert, hostNames, settings.ValidationMode, out List<string> errors, out List<string> warnings))
                {
                    if (warnings.Count > 0)
                    {
                        logger.LogWarning("Server certificate is valid but has warnings: {Warnings}", string.Join(Environment.NewLine, warnings));
                    }                    
                    return customerCert;
                }
                else
                {
                    throw new InvalidOperationException($"The server certificate is invalid: {string.Join(Environment.NewLine, errors)}");
                }
            }
            else
            {
                throw new InvalidOperationException($"No server certificate was found using the configured server certificate settings.");
            }
        }
        catch
        {
            customerCert?.Dispose();
            throw;
        }
    }

    public static X509Certificate2 CreateFromPem(string path, string keyPath)
    {
        var pemCert = X509Certificate2.CreateFromPemFile(path, keyPath);

        if (!OperatingSystem.IsWindows())
        {
            return pemCert;
        }

        try
        {
            return X509CertificateLoader.LoadPkcs12(pemCert.Export(X509ContentType.Pkcs12), password: null);
        }
        finally
        {
            pemCert.Dispose();
        }
    }

    public static X509Certificate2 FindInStore(StoreName storeName, StoreLocation storeLocation, string thumbprint)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Certificate store lookup is only supported on Windows.");
        }
        
        if (string.IsNullOrWhiteSpace(thumbprint))
        {
            return null;
        }

        using var store = new X509Store(storeName, storeLocation);
        store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);

        X509Certificate2Collection matches = store.Certificates.Find(X509FindType.FindByThumbprint, NormalizeThumbprint(thumbprint), validOnly: false);

        if (matches.Count == 0)
        {
            return null;
        }

        return matches[0];        
    }

    private static string NormalizeThumbprint(string thumbprint)
    {
        if (string.IsNullOrEmpty(thumbprint))
        {
            return null;
        }

        var sb = new StringBuilder(thumbprint.Length);

        foreach (char c in thumbprint)
        {
            if (Uri.IsHexDigit(c))
            {
                sb.Append(char.ToUpperInvariant(c));
            }
        }

        return sb.ToString();
    }
}
