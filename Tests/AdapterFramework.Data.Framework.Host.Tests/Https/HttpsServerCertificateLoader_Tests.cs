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
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using AdapterFramework.Data.Framework.Host.Configuration;
using AdapterFramework.Data.Framework.Host.Helpers;
using AdapterFramework.Data.Framework.Host.Https;
using AdapterFramework.Data.Framework.Host.Tests.Helpers;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AdapterFramework.Data.Framework.Host.Tests.Https;

public class HttpsServerCertificateLoader_Tests
{
    [Fact]
    public void TryLoad_UnsupportedSelectionMode_ReturnsUnsupportedSelector()
    {
        var configuration = new ServerCertificateSettings
        {
            SelectionMode = (CertificateSelectionMode)999,
        };

        var result = HttpsServerCertificateLoader.TryLoad(configuration, CertificateFactory.HostNames("loader", "loader.example.com"), NullLogger.Instance);

        Assert.False(result.IsSuccess);
        Assert.Contains("Unknown server certificate selection mode", result.FailureCheck, StringComparison.Ordinal);
    }
   
    [Fact]
    public void TryLoad_StoreThumbprint_WhenThumbprintNotValid_ReturnsInvalidThumbprint()
    {
        var configuration = new ServerCertificateSettings
        {
            SelectionMode = CertificateSelectionMode.Store,
            Thumbprint = Guid.NewGuid().ToString("N"),
            StoreName = StoreName.My,
            StoreLocation = StoreLocation.CurrentUser,
            ValidationMode = CertificateValidationMode.AllowExpiredAndRevoked,
        };

        var result = HttpsServerCertificateLoader.TryLoad(configuration, CertificateFactory.HostNames("loader", "loader.example.com"), NullLogger.Instance);

        Assert.False(result.IsSuccess);
        if (OperatingSystem.IsWindows())
        {
            Assert.Contains("Invalid thumbprint", result.FailureCheck);
        }
        else
        {
            Assert.Contains("PlatformNotSupportedException", result.FailureCheck, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void TryLoad_FilePathWithoutKeyPath_ReturnsCertificateNotFound()
    {
        using var fixture = new TestCertificateFixture();
        var configuration = new ServerCertificateSettings
        {
            SelectionMode = CertificateSelectionMode.Path,
            Path = fixture.PemPath,
            ValidationMode = CertificateValidationMode.AllowExpiredAndRevoked,
        };

        var result = HttpsServerCertificateLoader.TryLoad(configuration, CertificateFactory.HostNames("loader", "loader.example.com"), NullLogger.Instance);

        Assert.False(result.IsSuccess);
        Assert.Equal("CertificateNotFound", result.FailureCheck);
    }

    [Fact]
    public void TryLoad_MismatchedPrivateKey_PreservesDiagnosticMessage()
    {
        using var fixture = new TestCertificateFixture();
        using var mismatchedKey = RSA.Create(2048);
        File.WriteAllText(fixture.KeyPath, mismatchedKey.ExportPkcs8PrivateKeyPem());
        var configuration = new ServerCertificateSettings
        {
            SelectionMode = CertificateSelectionMode.Path,
            Path = fixture.PemPath,
            KeyPath = fixture.KeyPath,
            ValidationMode = CertificateValidationMode.AllowExpiredAndRevoked,
        };

        var result = HttpsServerCertificateLoader.TryLoad(configuration, CertificateFactory.HostNames("loader", "loader.example.com"), NullLogger.Instance);

        Assert.False(result.IsSuccess);
        Assert.Contains("CryptographicException", result.FailureCheck, StringComparison.Ordinal);
        Assert.Contains("key", result.FailureCheck, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TryLoad_FilePathPemAndKey_ReturnsSuccess()
    {
        using var fixture = new TestCertificateFixture();
        var configuration = new ServerCertificateSettings
        {
            SelectionMode = CertificateSelectionMode.Path,
            Path = fixture.PemPath,
            KeyPath = fixture.KeyPath,
            ValidationMode = CertificateValidationMode.AllowExpiredAndRevoked,
        };

        var result = HttpsServerCertificateLoader.TryLoad(configuration, CertificateFactory.HostNames("loader", "loader.example.com"), NullLogger.Instance);
        using var resolvedCertificate = result.ResolvedCertificate;

        Assert.True(result.IsSuccess);
        Assert.NotNull(resolvedCertificate);
        Assert.True(resolvedCertificate.Leaf.HasPrivateKey);
    }

    private sealed class TestCertificateFixture : IDisposable
    {
        private readonly X509Certificate2 _certificate;
        private readonly RSA _privateKey;

        public TestCertificateFixture()
        {
            WorkingDirectory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(WorkingDirectory);

            _privateKey = RSA.Create(2048);
            var request = new CertificateRequest("CN=AdapterFrameworkHostLoaderTest", _privateKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            var san = new SubjectAlternativeNameBuilder();
            san.AddDnsName("loader.example.com");
            request.CertificateExtensions.Add(san.Build());
            _certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));

            PemPath = Path.Combine(WorkingDirectory, "server.pem");
            KeyPath = Path.Combine(WorkingDirectory, "server.key");
            File.WriteAllText(PemPath, _certificate.ExportCertificatePem());
            File.WriteAllText(KeyPath, _privateKey.ExportPkcs8PrivateKeyPem());
        }

        public string WorkingDirectory { get; }

        public string PemPath { get; }

        public string KeyPath { get; }

        public void Dispose()
        {
            _certificate.Dispose();
            _privateKey.Dispose();

            if (Directory.Exists(WorkingDirectory))
            {
                Directory.Delete(WorkingDirectory, recursive: true);
            }
        }
    }
}
