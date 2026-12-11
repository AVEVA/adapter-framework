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
        string ekuOid = "1.3.6.1.5.5.7.3.1" /* serverAuth */,
        X509KeyUsageFlags? keyUsage = null)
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

        if (keyUsage is not null)
        {
            req.CertificateExtensions.Add(new X509KeyUsageExtension(keyUsage.Value, critical: true));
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
        
    public static CaChain CreateCaChain(
        string[] leafDnsNames,
        string rootSubject = "CN=Test Root CA",
        string intermediateSubject = "CN=Test Intermediate CA",
        int keySize = 2048)
    {
        // ---- Root CA ----
        using var rootKey = RSA.Create(keySize);
        var rootReq = new CertificateRequest(
            rootSubject, rootKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        rootReq.CertificateExtensions.Add(
            new X509BasicConstraintsExtension(
                certificateAuthority: true,
                hasPathLengthConstraint: true,
                pathLengthConstraint: 1,
                critical: true));
        rootReq.CertificateExtensions.Add(
            new X509KeyUsageExtension(
                X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign,
                critical: true));
        rootReq.CertificateExtensions.Add(
            new X509SubjectKeyIdentifierExtension(rootReq.PublicKey, false));

        var root = rootReq.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddYears(3));

        // ---- Intermediate CA ----
        using var intKey = RSA.Create(keySize);
        var intReq = new CertificateRequest(
            intermediateSubject, intKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        intReq.CertificateExtensions.Add(
            new X509BasicConstraintsExtension(
                certificateAuthority: true,
                hasPathLengthConstraint: true,
                pathLengthConstraint: 0,
                critical: true));
        intReq.CertificateExtensions.Add(
            new X509KeyUsageExtension(
                X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign,
                critical: true));
        intReq.CertificateExtensions.Add(
            new X509SubjectKeyIdentifierExtension(intReq.PublicKey, false));

        var intermediate = intReq.Create(
            root,
            DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddYears(2),
            RandomSerial());

        var intermediateWithKey = intermediate.CopyWithPrivateKey(intKey);
        intermediate.Dispose(); 
        intermediate = intermediateWithKey;

        // ---- Leaf ----
        using var leafKey = RSA.Create(keySize);
        var leafReq = new CertificateRequest(
            "CN=" + leafDnsNames.FirstOrDefault(),
            leafKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        leafReq.CertificateExtensions.Add(
            new X509BasicConstraintsExtension(
                certificateAuthority: false,
                hasPathLengthConstraint: false,
                pathLengthConstraint: 0,
                critical: true));

        var san = new SubjectAlternativeNameBuilder();
        foreach (var d in leafDnsNames)
        {
            san.AddDnsName(d);
        }
        leafReq.CertificateExtensions.Add(san.Build());

        leafReq.CertificateExtensions.Add(
            new X509KeyUsageExtension(
                X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment,
                critical: true));

        var eku = new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }; // serverAuth
        leafReq.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(eku, critical: false));
        leafReq.CertificateExtensions.Add(
            new X509SubjectKeyIdentifierExtension(leafReq.PublicKey, false));

        var leaf = leafReq.Create(
            intermediate,
            DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddYears(1),
            RandomSerial());

        var leafKeyPem = leafKey.ExportPkcs8PrivateKeyPem();

        return new CaChain(
            root,
            intermediate,
            leaf,
            leafKeyPem,
            leaf.ExportCertificatePem(),
            intermediate.ExportCertificatePem(),
            root.ExportCertificatePem());
    }

    private static byte[] RandomSerial()
    {
        var bytes = new byte[16];
        RandomNumberGenerator.Fill(bytes);
        bytes[0] &= 0x7F; // keep serial positive
        return bytes;
    }
}
