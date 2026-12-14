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
using AdapterFramework.Data.Framework.Host.Configuration;
using AdapterFramework.Data.Framework.Host.Helpers;
using Xunit;

namespace AdapterFramework.Data.Framework.Host.Tests.Helpers;

public class ServerCertificatePolicyValidator_Tests
{
    private static readonly string[] _dnsNames = ["h.example.com"];

    [Fact]
    public void ValidateRuntime_NullCertificate_Throws()
    {
        Assert.Throws<ArgumentNullException>(() =>
            ServerCertificatePolicyValidator.ValidateRuntime(
                null!, CertificateFactory.HostNames("h", "h.example.com"),
                CertificateValidationMode.Strict, out _, out _));
    }

    [Fact]
    public void ValidateRuntime_NullHostNames_Throws()
    {
        using var cert = CertificateFactory.Create(_dnsNames);
        Assert.Throws<ArgumentNullException>(() =>
            ServerCertificatePolicyValidator.ValidateRuntime(
                cert, null!, CertificateValidationMode.Strict, out _, out _));
    }
    
    [Fact]
    public void ValidateRuntime_NoPrivateKey_Fails()
    {
        using var cert = CertificateFactory.Create(_dnsNames, includePrivateKey: false);
        var ok = ServerCertificatePolicyValidator.ValidateRuntime(
            cert, CertificateFactory.HostNames("h", "h.example.com"),
            CertificateValidationMode.Strict, out var errors, out _);

        Assert.False(ok);
        Assert.Equal("Certificate does not have a private key.", errors[0]);
    }

    [Fact]
    public void ValidateRuntime_InsufficientKeySize_Fails()
    {
        using var cert = CertificateFactory.Create(_dnsNames, keySize: 1024);
        var ok = ServerCertificatePolicyValidator.ValidateRuntime(
            cert, CertificateFactory.HostNames("h", "h.example.com"),
            CertificateValidationMode.Strict, out var errors, out _);

        Assert.False(ok);
        Assert.Equal("Certificate does not have sufficient key strength.", errors[0]);
    }    

    [Fact]
    public void ValidateRuntime_NoSanExtension_Fails()
    {
        using var cert = CertificateFactory.Create(_dnsNames, includeSan: false);
        var ok = ServerCertificatePolicyValidator.ValidateRuntime(
            cert, CertificateFactory.HostNames("h", "h.example.com"),
            CertificateValidationMode.Strict, out var errors, out _);

        Assert.False(ok);
        Assert.Equal("SubjectAlternativeName extension is null.", errors[0]);
    }

    [Theory]
    [InlineData(null, "h.example.com", "h.example.com")]   // FQDN match
    [InlineData("h", "h.example.com", "h")]                // short-name match    
    [InlineData("h", "H.example.COM", "h.example.com")]    // case-insensitive
    [InlineData("h", "h.example.COM", "*.example.com")]    // wildcard dnsName
    public void SanMatch_Succeeds(string shortName, string fqdn, string sanDns)
    {
        using var cert = CertificateFactory.Create([sanDns]);
        var ok = ServerCertificatePolicyValidator.SanMatch(
            CertificateFactory.HostNames(shortName, fqdn), 
            cert.Extensions.OfType<X509SubjectAlternativeNameExtension>().FirstOrDefault().EnumerateDnsNames());

        Assert.True(ok);
    }

    [Fact]
    public void ValidateRuntime_HostnameMismatch_Fails()
    {
        using var cert = CertificateFactory.Create(["other.example.com"]);
        var ok = ServerCertificatePolicyValidator.ValidateRuntime(
            cert, CertificateFactory.HostNames("h", "h.example.com"),
            CertificateValidationMode.Strict, out var errors, out _);

        Assert.False(ok);
        Assert.StartsWith("Certificate SAN does not match host names", errors[0]);
    }
        
    [Fact]
    public void ValidateRuntime_Expired_Strict_Fails()
    {
        using var cert = CertificateFactory.Create(
            _dnsNames,
            notBefore: DateTimeOffset.UtcNow.AddDays(-30),
            notAfter: DateTimeOffset.UtcNow.AddDays(-1));

        var ok = ServerCertificatePolicyValidator.ValidateRuntime(
            cert, CertificateFactory.HostNames("h", "h.example.com"),
            CertificateValidationMode.Strict, out var errors, out _, allowUntrustedRoot: true);

        Assert.False(ok);
        Assert.True(errors.Any(e => e.StartsWith("Chain status: NotTimeValid", StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public void ValidateRuntime_Expired_AllowExpiredAndRevoked_Succeeds()
    {
        using var cert = CertificateFactory.Create(
            _dnsNames,
            notBefore: DateTimeOffset.UtcNow.AddDays(-30),
            notAfter: DateTimeOffset.UtcNow.AddDays(-1));

        var ok = ServerCertificatePolicyValidator.ValidateRuntime(
            cert, CertificateFactory.HostNames("h", "h.example.com"),
            CertificateValidationMode.AllowExpiredAndRevoked, out var errors, out _, allowUntrustedRoot: true);

        Assert.True(ok);
    }

    [Fact]
    public void ValidateRuntime_Strict_Succeeds()
    {
        using var cert = CertificateFactory.Create(
            _dnsNames,
            notBefore: DateTimeOffset.UtcNow.AddDays(-30),
            notAfter: DateTimeOffset.UtcNow.AddDays(10));

        var ok = ServerCertificatePolicyValidator.ValidateRuntime(
            cert, CertificateFactory.HostNames("h", "h.example.com"),
            CertificateValidationMode.Strict, out var errors, out _, allowUntrustedRoot: true);

        Assert.True(ok);
    }

    [Fact]
    public void ValidateRuntime_ClientAuthOnlyEku_Fails()
    {
        using var cert = CertificateFactory.Create(_dnsNames, ekuOid: "1.3.6.1.5.5.7.3.2");
        var ok = ServerCertificatePolicyValidator.ValidateRuntime(
            cert, CertificateFactory.HostNames("h", "h.example.com"),
            CertificateValidationMode.AllowExpiredAndRevoked, out var errors, out _, allowUntrustedRoot: true);

        Assert.False(ok);
        Assert.Contains(errors, e => e.Contains("Extended Key Usage doesn't include Server Authentication", StringComparison.Ordinal));
    }

    [Fact]
    public void ValidateRuntime_NoEku_SucceedsWithWarning()
    {
        using var cert = CertificateFactory.Create(_dnsNames, includeEku: false);
        var ok = ServerCertificatePolicyValidator.ValidateRuntime(
            cert, CertificateFactory.HostNames("h", "h.example.com"),
            CertificateValidationMode.AllowExpiredAndRevoked, out _, out var warnings, allowUntrustedRoot: true);

        Assert.True(ok);
        Assert.Contains(warnings, w => w.Contains("Extended Key Usage", StringComparison.Ordinal));
    }

    [Fact]
    public void ValidateRuntime_KeyUsageWithoutDigitalSignature_Fails()
    {
        using var cert = CertificateFactory.Create(_dnsNames, keyUsage: X509KeyUsageFlags.KeyEncipherment);
        var ok = ServerCertificatePolicyValidator.ValidateRuntime(
            cert, CertificateFactory.HostNames("h", "h.example.com"),
            CertificateValidationMode.AllowExpiredAndRevoked, out var errors, out _, allowUntrustedRoot: true);

        Assert.False(ok);
        Assert.Contains(errors, e => e.Contains("DigitalSignature", StringComparison.Ordinal));
    }
    
    [Fact]
    public void ValidateRuntime_MissingIntermediate_AllowPartialChain()
    {
        using var caChain = CertificateFactory.CreateCaChain(_dnsNames);
        using var leafKey = RSA.Create();
        leafKey.ImportFromPem(caChain.LeafKeyPem);
        using var leafWithKey = caChain.Leaf.CopyWithPrivateKey(leafKey);

        var ok = ServerCertificatePolicyValidator.ValidateRuntime(
            leafWithKey, CertificateFactory.HostNames("h", "h.example.com"),
            CertificateValidationMode.AllowExpiredAndRevoked, out var errors, out var warnings, allowUntrustedRoot: true);

        Assert.True(ok);
        Assert.Contains(warnings, w => w.Contains("PartialChain", StringComparison.Ordinal));        
    }

    [Fact]
    public void ValidateRuntime_IntermediateAndRootSupplied_SucceedsWithUntrustedRootWarning()
    {
        using var caChain = CertificateFactory.CreateCaChain(_dnsNames);
        using var leafKey = RSA.Create();
        leafKey.ImportFromPem(caChain.LeafKeyPem);
        using var leafWithKey = caChain.Leaf.CopyWithPrivateKey(leafKey);

        var ok = ServerCertificatePolicyValidator.ValidateRuntime(
            leafWithKey, CertificateFactory.HostNames("h", "h.example.com"),
            CertificateValidationMode.AllowExpiredAndRevoked, out var errors, out var warnings, allowUntrustedRoot: true,
            intermediates: [caChain.Intermediate, caChain.Root]);

        Assert.True(ok, string.Join(" | ", errors));
        Assert.Contains(warnings, w => w.Contains("untrusted root", StringComparison.Ordinal));       
    }

    [Fact]
    public void ValidateRuntime_UntrustedRootNotAllowed_Fails()
    {
        using var cert = CertificateFactory.Create(_dnsNames);
        var ok = ServerCertificatePolicyValidator.ValidateRuntime(
            cert, CertificateFactory.HostNames("h", "h.example.com"),
            CertificateValidationMode.AllowExpiredAndRevoked, out var errors, out _);

        Assert.False(ok);
        Assert.Contains(errors, e => e.Contains("UntrustedRoot", StringComparison.Ordinal));
    }

    [Fact]
    public void ValidateRuntime_Expired_AllowExpiredAndRevoked_WarnsWithExpiry()
    {
        using var cert = CertificateFactory.Create(_dnsNames,
            notBefore: DateTimeOffset.UtcNow.AddDays(-30), notAfter: DateTimeOffset.UtcNow.AddDays(-1));

        var ok = ServerCertificatePolicyValidator.ValidateRuntime(
            cert, CertificateFactory.HostNames("h", "h.example.com"),
            CertificateValidationMode.AllowExpiredAndRevoked, out _, out var warnings, allowUntrustedRoot: true);

        Assert.True(ok);
        Assert.Contains(warnings, w => w.Contains("not within its validity period", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(CertificateValidationMode.AllowExpiredAndRevoked, true)]
    [InlineData(CertificateValidationMode.Strict, false)]
    public void ValidateRuntime_NotYetValid_FollowsValidationMode(CertificateValidationMode mode, bool expected)
    {
        using var cert = CertificateFactory.Create(_dnsNames,
            notBefore: DateTimeOffset.UtcNow.AddDays(1), notAfter: DateTimeOffset.UtcNow.AddDays(30));

        var ok = ServerCertificatePolicyValidator.ValidateRuntime(
            cert, CertificateFactory.HostNames("h", "h.example.com"),
            mode, out var errors, out var warnings, allowUntrustedRoot: true);

        Assert.Equal(expected, ok);
        if (expected)
        {
            Assert.Contains(warnings, w => w.Contains("not within its validity period", StringComparison.Ordinal));
        }
        else
        {
            Assert.Contains(errors, e => e.Contains("NotTimeValid", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void ValidateRuntime_EcdsaP256_Succeeds()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=h.example.com", ecdsa, HashAlgorithmName.SHA256);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("h.example.com");
        request.CertificateExtensions.Add(san.Build());
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));

        var ok = ServerCertificatePolicyValidator.ValidateRuntime(
            cert, CertificateFactory.HostNames("h", "h.example.com"),
            CertificateValidationMode.AllowExpiredAndRevoked, out var errors, out _, allowUntrustedRoot: true);

        Assert.True(ok, string.Join(Environment.NewLine, errors));
    }

    [Theory]
    [InlineData("h", null, "*.example.com")]                // FQDN not resolved: no match, no exception
    [InlineData("h", "a.b.example.com", "*.example.com")]   // wildcard covers one label only
    [InlineData("h", "h.example.com", "*.other.com")]
    [InlineData("h", "h.example.com", "other.example.com")]
    public void SanMatch_NoMatch_ReturnsFalse(string shortName, string fqdn, string sanDns)
    {
        Assert.False(ServerCertificatePolicyValidator.SanMatch(CertificateFactory.HostNames(shortName, fqdn), [sanDns]));
    }
}
