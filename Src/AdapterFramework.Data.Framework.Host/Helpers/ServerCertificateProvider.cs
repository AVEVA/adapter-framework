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
        return Resolve(settings, hostNames, logger, logWarnings, null, out _);
    }

    internal static ResolvedServerCertificate Resolve(
        ServerCertificateSettings settings,
        HostNameSet hostNames,
        ILogger logger,
        bool logWarnings,
        ResolvedServerCertificate reusableStoreCertificate,
        out IReadOnlyList<string> warnings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(hostNames);

        warnings = [];
        X509Certificate2 leaf;
        X509Certificate2Collection intermediates;
        var loadedFromStore = false;

        switch (settings.SelectionMode)
        {
            case CertificateSelectionMode.Path:
                (leaf, intermediates) = CreateFromPem(settings.Path, settings.KeyPath);
                break;
            case CertificateSelectionMode.Store:
                leaf = FindInStoreEntry(settings.StoreName, settings.StoreLocation, settings.Thumbprint);
                intermediates = new X509Certificate2Collection();
                loadedFromStore = true;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(settings), settings.SelectionMode, "Unknown server certificate selection mode");
        }

        try
        {
            if (leaf is not null)
            {
                if (ServerCertificatePolicyValidator.ValidateRuntime(
                        leaf,
                        hostNames,
                        settings.ValidationMode,
                        out List<string> errors,
                        out List<string> validationWarnings,
                        allowUntrustedRoot: true,
                        intermediates))
                {
                    warnings = validationWarnings;
                    if (logWarnings && validationWarnings.Count > 0)
                    {
                        logger.LogWarning("Server certificate is valid but has warnings: {Warnings}", string.Join("; ", validationWarnings));
                    }

                    if (loadedFromStore
                        && reusableStoreCertificate is not null
                        && string.Equals(
                            NormalizeThumbprint(leaf.Thumbprint, out var normalizedThumbprint, out var errorMessage) ? normalizedThumbprint : null,
                            NormalizeThumbprint(reusableStoreCertificate.Leaf.Thumbprint, out var normalizedReusableThumbprint, out var reusableCertErrorMessage) ? normalizedReusableThumbprint : null,
                            StringComparison.Ordinal))
                    {
                        leaf.Dispose();
                        leaf = null;
                        DisposeCertificates(intermediates);
                        intermediates = null;
                        return reusableStoreCertificate;
                    }

                    if (loadedFromStore)
                    {
                        var exportedCertificate = ExportStoreCertificate(leaf);
                        if (!ReferenceEquals(exportedCertificate, leaf))
                        {
                            leaf.Dispose();
                            leaf = exportedCertificate;
                        }
                    }

                    return new ResolvedServerCertificate(leaf, intermediates, validationWarnings);
                }
                else
                {
                    throw new InvalidOperationException($"The server certificate is invalid: {string.Join("; ", errors)}");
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
            DisposeCertificates(intermediates);
            throw;
        }
    }

    public static (X509Certificate2 Leaf, X509Certificate2Collection Intermediates) CreateFromPem(string path, string keyPath)
    {
        var pemLeaf = X509Certificate2.CreateFromPemFile(path, keyPath);

        var bundle = new X509Certificate2Collection();
        bundle.ImportFromPemFile(path);
        var intermediates = new X509Certificate2Collection();

        foreach (var cert in bundle.Skip(1))
        {
            if (cert.SubjectName.RawData.AsSpan().SequenceEqual(cert.IssuerName.RawData))
            {
                cert.Dispose();   // self-signed root: clients already have it, and it shouldn't go into the CA store
                continue;
            }

            intermediates.Add(cert);
        }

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
        var certificate = FindInStoreEntry(storeName, storeLocation, thumbprint);
        if (certificate is null)
        {
            return null;
        }

        var exportedCertificate = ExportStoreCertificate(certificate);
        if (!ReferenceEquals(exportedCertificate, certificate))
        {
            certificate.Dispose();
        }

        return exportedCertificate;
    }

    private static X509Certificate2 FindInStoreEntry(StoreName storeName, StoreLocation storeLocation, string thumbprint)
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

        if (!NormalizeThumbprint(thumbprint, out var normalizedThumbprint, out var errorMessage))
        {
            throw new InvalidOperationException($"Invalid thumbprint \"{thumbprint}\" provided for certificate store lookup. {errorMessage}");
        }

        X509Certificate2Collection matches = all.Find(X509FindType.FindByThumbprint, normalizedThumbprint, validOnly: false);
        var result = matches.Count > 0 ? matches[0] : null;

        foreach (X509Certificate2 cert in all.Concat(matches))
        {
            if (!ReferenceEquals(cert, result))
            {
                cert.Dispose();
            }
        }

        return result;
    }

    private static X509Certificate2 ExportStoreCertificate(X509Certificate2 certificate)
    {
        try
        {
            return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pfx), password: null);
        }
        catch (CryptographicException)
        {
            return certificate;
        }
    }

    private static void DisposeCertificates(X509Certificate2Collection certificates)
    {
        if (certificates is null)
        {
            return;
        }

        foreach (var certificate in certificates)
        {
            certificate.Dispose();
        }
    }

    internal static bool NormalizeThumbprint(string thumbprint, out string normalizedThumbprint, out string errorMessage)
    {
        normalizedThumbprint = null;
        errorMessage = null;

        if (string.IsNullOrEmpty(thumbprint))
        {   
            return false;   
        }
                
        var sb = new StringBuilder(thumbprint.Length);

        foreach (char c in thumbprint)
        {
            if (Uri.IsHexDigit(c))
            {
                sb.Append(char.ToUpperInvariant(c));
            }
            else if (!(char.IsWhiteSpace(c) 
                || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format))
            {
                errorMessage = $"The thumbprint contains invalid character '{c}'.";
                return false;
            }
        }

        normalizedThumbprint = sb.ToString();

        if (normalizedThumbprint.Length != ConfigurationConstants.CertificateThumbprintLength)
        {
            errorMessage = $"The thumbprint must be {ConfigurationConstants.CertificateThumbprintLength} characters long.";
            return false;
        }

        return true;
    }
}
