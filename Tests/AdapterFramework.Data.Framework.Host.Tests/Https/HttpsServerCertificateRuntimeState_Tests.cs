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
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using AdapterFramework.Data.Framework.Host.Configuration;
using AdapterFramework.Data.Framework.Host.Https;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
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
        var logger = new TestLogger();

        using var runtimeState = new HttpsServerCertificateRuntimeState(configuration, logger, utcNowProvider: () => now);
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
        var logger = new TestLogger();
        var currentUtcNow = now;

        using var runtimeState = new HttpsServerCertificateRuntimeState(configuration, logger, utcNowProvider: () => currentUtcNow);
        runtimeState.RefreshNow("Startup");

        Assert.NotNull(runtimeState.GetActiveCertificate());

        configuration[ConfigurationConstants.HttpsServerCertificatePathKey] = Path.Combine(fixture.WorkingDirectory, "missing.pfx");
        configuration[ConfigurationConstants.HttpsServerCertificateValidationModeKey] = nameof(HttpsServerCertificateValidationMode.Strict);
        currentUtcNow = now.AddDays(2);

        runtimeState.RefreshNow("HttpsServerCertificateConfigChanged");

        Assert.Null(runtimeState.GetActiveCertificate());
    }

    [Fact]
    public void RefreshNow_WhenNoValidCertificateThenValidCertificate_LogsRecovery()
    {
        var now = DateTime.UtcNow;
        using var fixture = new TestCertificateFixture(now.AddDays(-1), now.AddDays(10));

        var settings = new Dictionary<string, string>
        {
            [ConfigurationConstants.HttpsServerCertificateSelectionModeKey] = nameof(HttpsCertificateSelectionMode.Path),
            [ConfigurationConstants.HttpsServerCertificatePathKey] = Path.Combine(fixture.WorkingDirectory, "missing.pem"),
            [ConfigurationConstants.HttpsServerCertificateKeyPathKey] = Path.Combine(fixture.WorkingDirectory, "missing.key"),
            [ConfigurationConstants.HttpsServerCertificateValidationModeKey] = nameof(HttpsServerCertificateValidationMode.AllowExpiredAndRevoked),
        };

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var logger = new TestLogger();

        using var runtimeState = new HttpsServerCertificateRuntimeState(configuration, logger, utcNowProvider: () => now);
        runtimeState.RefreshNow("Startup");

        configuration[ConfigurationConstants.HttpsServerCertificatePathKey] = fixture.CertificatePath;
        configuration[ConfigurationConstants.HttpsServerCertificateKeyPathKey] = fixture.KeyPath;

        runtimeState.RefreshNow("HttpsServerCertificateConfigChanged");

        Assert.Contains(logger.Entries,
            entry => entry.Level == LogLevel.Information
                  && entry.Message.Contains("HTTPS listener recovered after certificate availability failure", StringComparison.InvariantCulture));
    }

    [Fact]
    public void RefreshNow_WhenConfiguredCertificateReplacesLastKnownGood_LogsReplacement()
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
        var logger = new TestLogger();

        using var runtimeState = new HttpsServerCertificateRuntimeState(configuration, logger, utcNowProvider: () => now);
        runtimeState.RefreshNow("Startup");

        configuration[ConfigurationConstants.HttpsServerCertificatePathKey] = Path.Combine(fixture.WorkingDirectory, "missing.pem");
        configuration[ConfigurationConstants.HttpsServerCertificateKeyPathKey] = Path.Combine(fixture.WorkingDirectory, "missing.key");
        runtimeState.RefreshNow("HttpsServerCertificateConfigChanged");

        configuration[ConfigurationConstants.HttpsServerCertificatePathKey] = fixture.CertificatePath;
        configuration[ConfigurationConstants.HttpsServerCertificateKeyPathKey] = fixture.KeyPath;
        runtimeState.RefreshNow("HttpsServerCertificateConfigChanged");

        Assert.Contains(logger.Entries,
            entry => entry.Level == LogLevel.Information
                  && entry.Message.Contains("replacing last-known-good", StringComparison.InvariantCulture));
    }

    [Fact]
    public void RefreshNow_WhenCertificateThumbprintChanges_LogsThumbprintUpdate()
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
        var logger = new TestLogger();

        using var runtimeState = new HttpsServerCertificateRuntimeState(configuration, logger, utcNowProvider: () => now);
        runtimeState.RefreshNow("Startup");

        configuration[ConfigurationConstants.HttpsServerCertificatePathKey] = fixture.SecondCertificatePath;
        configuration[ConfigurationConstants.HttpsServerCertificateKeyPathKey] = fixture.SecondKeyPath;
        runtimeState.RefreshNow("HttpsServerCertificateConfigChanged");

        Assert.Contains(logger.Entries,
            entry => entry.Level == LogLevel.Information
                  && entry.Message.Contains("HTTPS certificate update applied", StringComparison.InvariantCulture)
                  && entry.Message.Contains(fixture.SecondThumbprint, StringComparison.InvariantCultureIgnoreCase));
    }

    [Fact]
    public void RefreshNow_WhenThresholdAlreadyLogged_LogsExpirationWarningOnlyOnce()
    {
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        using var fixture = new TestCertificateFixture(now.AddDays(-1), now.AddDays(29).AddHours(8));

        var settings = new Dictionary<string, string>
        {
            [ConfigurationConstants.HttpsServerCertificateSelectionModeKey] = nameof(HttpsCertificateSelectionMode.Path),
            [ConfigurationConstants.HttpsServerCertificatePathKey] = fixture.CertificatePath,
            [ConfigurationConstants.HttpsServerCertificateKeyPathKey] = fixture.KeyPath,
            [ConfigurationConstants.HttpsServerCertificateValidationModeKey] = nameof(HttpsServerCertificateValidationMode.AllowExpiredAndRevoked),
        };

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var logger = new TestLogger();

        using var runtimeState = new HttpsServerCertificateRuntimeState(configuration, logger, utcNowProvider: () => now);
        runtimeState.RefreshNow("Startup");
        runtimeState.RefreshNow("HttpsServerCertificateConfigChanged");

        var expirationWarnings = logger.Entries.Where(entry => entry.Message.Contains("Certificate role AdapterEndpointCertificate expires", StringComparison.InvariantCulture)).ToList();
        Assert.Single(expirationWarnings);
        Assert.Contains("29 day(s) and 8 hour(s)", expirationWarnings[0].Message, StringComparison.InvariantCulture);
    }

    [Fact]
    public void RefreshNow_WhenPeriodicRetryWithExpiredCertificate_DoesNotLogExpiredWarning()
    {
        var now = DateTime.UtcNow;
        using var fixture = new TestCertificateFixture(now.AddDays(-3), now.AddDays(-1));

        var settings = new Dictionary<string, string>
        {
            [ConfigurationConstants.HttpsServerCertificateSelectionModeKey] = nameof(HttpsCertificateSelectionMode.Path),
            [ConfigurationConstants.HttpsServerCertificatePathKey] = fixture.CertificatePath,
            [ConfigurationConstants.HttpsServerCertificateKeyPathKey] = fixture.KeyPath,
            [ConfigurationConstants.HttpsServerCertificateValidationModeKey] = nameof(HttpsServerCertificateValidationMode.AllowExpiredAndRevoked),
        };

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var logger = new TestLogger();

        using var runtimeState = new HttpsServerCertificateRuntimeState(configuration, logger, utcNowProvider: () => now);
        runtimeState.RefreshNow("Startup");
        runtimeState.RefreshNow("PeriodicRetry");

        var expiredWarnings = logger.Entries.Where(entry => entry.Message.Contains("HTTPS certificate warning for selector", StringComparison.InvariantCulture)
                                                            && entry.Message.Contains("Expired", StringComparison.InvariantCulture)).ToList();

        Assert.Single(expiredWarnings);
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

            CertificatePath = Path.Combine(WorkingDirectory, "server.pem");
            KeyPath = Path.Combine(WorkingDirectory, "server.key");
            var certificate = CreatePemCertificate(notBefore, notAfter, CertificatePath, KeyPath, out var thumbprint);
            FirstThumbprint = thumbprint;
            certificate.Dispose();

            SecondCertificatePath = Path.Combine(WorkingDirectory, "server2.pem");
            SecondKeyPath = Path.Combine(WorkingDirectory, "server2.key");
            var secondCertificate = CreatePemCertificate(notBefore, notAfter.AddDays(1), SecondCertificatePath, SecondKeyPath, out var secondThumbprint);
            SecondThumbprint = secondThumbprint;
            secondCertificate.Dispose();
        }

        public string CertificatePath { get; }

        public string KeyPath { get; }

        public string SecondCertificatePath { get; }

        public string SecondKeyPath { get; }

        public string FirstThumbprint { get; }

        public string SecondThumbprint { get; }

        public string WorkingDirectory { get; }

        public void Dispose()
        {
            if (Directory.Exists(WorkingDirectory))
            {
                Directory.Delete(WorkingDirectory, recursive: true);
            }
        }

        private static X509Certificate2 CreatePemCertificate(DateTime notBefore, DateTime notAfter, string certificatePath, string keyPath, out string thumbprint)
        {
            using var privateKey = RSA.Create(2048);
            var request = new CertificateRequest("CN=AdapterFrameworkHostTest", privateKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            var certificate = request.CreateSelfSigned(notBefore, notAfter);

            File.WriteAllText(certificatePath, certificate.ExportCertificatePem());
            File.WriteAllText(keyPath, privateKey.ExportPkcs8PrivateKeyPem());

            thumbprint = certificate.Thumbprint;
            return certificate;
        }
    }

    private sealed class TestLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable BeginScope<TState>(TState state)
        {
            return NullScope.Instance;
        }

        public bool IsEnabled(LogLevel logLevel)
        {
            return true;
        }

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception, Func<TState, Exception, string> formatter)
        {
            Entries.Add((logLevel, formatter(state, exception)));
        }
    }

    private sealed class NullScope : IDisposable
    {
        public static NullScope Instance { get; } = new();

        public void Dispose()
        {
        }
    }
}
