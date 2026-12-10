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
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using AdapterFramework.Data.Framework.Host.Configuration;
using AdapterFramework.Data.Framework.Host.Https;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace AdapterFramework.Data.Framework.Host.Tests.Https;

public class HttpsServerCertificateRuntimeState_Tests
{
    [Fact]
    public void Validate_WhenStrictAndExpired_ReturnsFailure()
    {
        using var certificate = CreateSelfSignedCertificate(DateTimeOffset.UtcNow.AddDays(-4), DateTimeOffset.UtcNow.AddDays(-1));

        var result = HttpsServerCertificateValidator.Validate(
            new HttpsServerCertificateConfiguration { ValidationMode = HttpsServerCertificateValidationMode.Strict },
            certificate,
            DateTime.UtcNow);

        Assert.False(result.IsSuccess);
        Assert.Equal("Expired", result.FailureCheck);
    }

    [Fact]
    public void Validate_WhenAllowExpiredAndRevokedAndExpired_ReturnsSuccessWithWarning()
    {
        using var certificate = CreateSelfSignedCertificate(DateTimeOffset.UtcNow.AddDays(-4), DateTimeOffset.UtcNow.AddDays(-1));

        var result = HttpsServerCertificateValidator.Validate(
            new HttpsServerCertificateConfiguration { ValidationMode = HttpsServerCertificateValidationMode.AllowExpiredAndRevoked },
            certificate,
            DateTime.UtcNow);

        Assert.True(result.IsSuccess);
        Assert.Contains("Expired", result.Warnings);
    }

    [Fact]
    public void RefreshNow_WhenReplacementInvalid_KeepsLastKnownGood()
    {
        var now = DateTime.UtcNow;
        using var fixture = new TestCertificateFixture(now.AddDays(-1), now.AddDays(10));

        var settings = new Dictionary<string, string>
        {
            [ConfigurationConstants.HttpsServerCertificateSelectionModeKey] = nameof(HttpsCertificateSelectionMode.Path),
            [ConfigurationConstants.HttpsServerCertificatePathKey] = fixture.CertificatePath,
            [ConfigurationConstants.HttpsServerCertificateKeyPathKey] = fixture.KeyPath,
            [ConfigurationConstants.HttpsServerCertificateValidationModeKey] = nameof(HttpsServerCertificateValidationMode.AllowExpiredAndRevoked),
        };

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var logger = new Mock<ILogger>();

        using var runtimeState = new HttpsServerCertificateRuntimeState(configuration, logger.Object, utcNowProvider: () => now);
        runtimeState.RefreshNow("Startup");
        var firstCertificate = runtimeState.GetActiveCertificate();

        Assert.NotNull(firstCertificate);

        configuration[ConfigurationConstants.HttpsServerCertificatePathKey] = Path.Combine(fixture.WorkingDirectory, "missing.pfx");

        runtimeState.RefreshNow("HttpsServerCertificateConfigChanged");
        var secondCertificate = runtimeState.GetActiveCertificate();

        Assert.NotNull(secondCertificate);
        Assert.Equal(firstCertificate.Thumbprint, secondCertificate.Thumbprint);
    }

    [Fact]
    public void RefreshNow_WhenLastKnownGoodExpiresInStrictMode_FailsClosed()
    {
        var now = DateTime.UtcNow;
        using var fixture = new TestCertificateFixture(now.AddDays(-1), now.AddDays(1));

        var settings = new Dictionary<string, string>
        {
            [ConfigurationConstants.HttpsServerCertificateSelectionModeKey] = nameof(HttpsCertificateSelectionMode.Path),
            [ConfigurationConstants.HttpsServerCertificatePathKey] = fixture.CertificatePath,
            [ConfigurationConstants.HttpsServerCertificateKeyPathKey] = fixture.KeyPath,
            [ConfigurationConstants.HttpsServerCertificateValidationModeKey] = nameof(HttpsServerCertificateValidationMode.AllowExpiredAndRevoked),
        };

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var logger = new Mock<ILogger>();
        var currentUtcNow = now;

        using var runtimeState = new HttpsServerCertificateRuntimeState(configuration, logger.Object, utcNowProvider: () => currentUtcNow);
        runtimeState.RefreshNow("Startup");

        Assert.NotNull(runtimeState.GetActiveCertificate());

        configuration[ConfigurationConstants.HttpsServerCertificatePathKey] = Path.Combine(fixture.WorkingDirectory, "missing.pfx");
        configuration[ConfigurationConstants.HttpsServerCertificateValidationModeKey] = nameof(HttpsServerCertificateValidationMode.Strict);
        currentUtcNow = now.AddDays(2);

        runtimeState.RefreshNow("HttpsServerCertificateConfigChanged");

        Assert.Null(runtimeState.GetActiveCertificate());
    }

    private static X509Certificate2 CreateSelfSignedCertificate(DateTimeOffset notBefore, DateTimeOffset notAfter)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=AdapterFrameworkHostTest", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return request.CreateSelfSigned(notBefore, notAfter);
    }

    private sealed class TestCertificateFixture : IDisposable
    {
        public TestCertificateFixture(DateTime notBefore, DateTime notAfter)
        {
            WorkingDirectory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(WorkingDirectory);

            using var privateKey = RSA.Create(2048);
            var request = new CertificateRequest("CN=AdapterFrameworkHostTest", privateKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var certificate = request.CreateSelfSigned(notBefore, notAfter);

            CertificatePath = Path.Combine(WorkingDirectory, "server.pem");
            KeyPath = Path.Combine(WorkingDirectory, "server.key");
            File.WriteAllText(CertificatePath, certificate.ExportCertificatePem());
            File.WriteAllText(KeyPath, privateKey.ExportPkcs8PrivateKeyPem());
        }

        public string CertificatePath { get; }

        public string KeyPath { get; }

        public string WorkingDirectory { get; }

        public void Dispose()
        {
            if (Directory.Exists(WorkingDirectory))
            {
                Directory.Delete(WorkingDirectory, recursive: true);
            }
        }
    }
}
