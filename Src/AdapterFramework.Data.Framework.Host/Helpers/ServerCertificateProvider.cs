using System;
using System.Collections.Generic;
using System.Security.Cryptography.X509Certificates;
using AdapterFramework.Data.Framework.Host.Configuration;

namespace AdapterFramework.Data.Framework.Host.Helpers;

public static class ServerCertificateProvider
{
    public static X509Certificate2 Resolve(ServerCertificateSettings settings, HostNameSet hostNames)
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
                if (ServerCertificatePolicyValidator.ValidateRuntime(customerCert, hostNames, settings.ValidationMode, out List<string> errors))
                {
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
            return X509CertificateLoader.LoadPkcs12(pemCert.Export(X509ContentType.Pkcs12), password: null, X509KeyStorageFlags.EphemeralKeySet);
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

        X509Certificate2Collection matches = store.Certificates.Find(X509FindType.FindByThumbprint, thumbprint, validOnly: false);

        if (matches.Count == 0)
        {
            return null;
        }

        var found = matches[0];
        return X509CertificateLoader.LoadPkcs12(found.Export(X509ContentType.Pkcs12), password: null, keyStorageFlags: X509KeyStorageFlags.EphemeralKeySet);        
    }
}
