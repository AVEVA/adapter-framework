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
using System.Text;
using AdapterFramework.Data.Framework.Host.Configuration;
using Microsoft.Extensions.Logging;

namespace AdapterFramework.Data.Framework.Host.Helpers;

internal static class ServerCertificateProvider
{
    public static ResolvedServerCertificate Resolve(
        ServerCertificateSettings settings,
        HostNameSet hostNames,
        ILogger logger,
        bool logWarnings = true)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(hostNames);

        X509Certificate2 leaf;
        X509Certificate2Collection intermediates;

        switch (settings.SelectionMode)
        {
            case CertificateSelectionMode.Path:
                (leaf, intermediates) = CreateFromPem(settings.Path, settings.KeyPath);
                break;
            case CertificateSelectionMode.Store:
                leaf = FindInStore(settings.StoreName, settings.StoreLocation, settings.Thumbprint);
                intermediates = new X509Certificate2Collection();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(settings), settings.SelectionMode, "Unknown server certificate selection mode");
        }

        try
        {
            if (leaf is not null)
            {
                if (ServerCertificatePolicyValidator.ValidateRuntime(leaf, hostNames, settings.ValidationMode, out List<string> errors, out List<string> warnings, allowUntrustedRoot: true, intermediates))
                {
                    if (logWarnings && warnings.Count > 0)
                    {
                        logger.LogWarning("Server certificate is valid but has warnings: {Warnings}", string.Join(Environment.NewLine, warnings));
                    }
                    return new ResolvedServerCertificate(leaf, intermediates, warnings);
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
            leaf?.Dispose();
            foreach (var i in intermediates)
            {
                i.Dispose();
            }
            throw;
        }
    }

    public static (X509Certificate2 Leaf, X509Certificate2Collection Intermediates) CreateFromPem(string path, string keyPath)
    {
        var pemLeaf = X509Certificate2.CreateFromPemFile(path, keyPath);

        var bundle = new X509Certificate2Collection();
        bundle.ImportFromPemFile(path);
        var intermediates = new X509Certificate2Collection(bundle.Skip(1).ToArray());

        X509Certificate2 leaf;
        if (!OperatingSystem.IsWindows())
        {
            leaf = pemLeaf;
        }
        else
        {
            try
            {
                leaf = X509CertificateLoader.LoadPkcs12(pemLeaf.Export(X509ContentType.Pkcs12), password: null);
            }
            finally
            {
                pemLeaf.Dispose();
            }
        }

        return (leaf, intermediates);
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

        X509Certificate2Collection all = store.Certificates;
        X509Certificate2Collection matches = all.Find(X509FindType.FindByThumbprint, NormalizeThumbprint(thumbprint), validOnly: false);
        var matchingCertificate = matches.Count > 0 ? matches[0] : null;
        X509Certificate2 result = matchingCertificate;
        if (matchingCertificate is not null)
        {
            try
            {
                result = X509CertificateLoader.LoadPkcs12(matchingCertificate.Export(X509ContentType.Pfx), password: null);
            }
            catch (CryptographicException)
            {
                result = matchingCertificate;
            }
        }

        foreach (X509Certificate2 cert in all.Concat(matches))
        {
            if (!ReferenceEquals(cert, result))
            {
                cert.Dispose();
            }
        }

        return result;
    }

    internal static string NormalizeThumbprint(string thumbprint)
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
