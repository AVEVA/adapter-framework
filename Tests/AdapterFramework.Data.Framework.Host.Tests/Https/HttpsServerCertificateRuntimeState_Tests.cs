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
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;
using AdapterFramework.Data.Framework.Host.Configuration;
using AdapterFramework.Data.Framework.Host.Helpers;
using AdapterFramework.Data.Framework.Host.Https;
using AdapterFramework.Data.Framework.Host.Tests.Helpers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Xunit;

namespace AdapterFramework.Data.Framework.Host.Tests.Https;

public class HttpsServerCertificateRuntimeState_Tests
{
    private static readonly HostNameSet HostNames = CertificateFactory.HostNames("AdapterFrameworkHostTest", "AdapterFrameworkHostTest.example.com");

    [Fact]
    public void Validate_WhenStrictAndExpired_ReturnsFailure()
    {
        using var certificate = CreateSelfSignedCertificate(DateTimeOffset.UtcNow.AddDays(-4), DateTimeOffset.UtcNow.AddDays(-1));
        using var resolvedCertificate = new ResolvedServerCertificate(certificate, new X509Certificate2Collection());

        var result = HttpsServerCertificateValidator.Validate(
            new ServerCertificateSettings { ValidationMode = CertificateValidationMode.Strict },
            resolvedCertificate,
            HostNames);

        Assert.False(result.IsSuccess);
        Assert.Contains("NotTimeValid", result.FailureCheck, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_WhenAllowExpiredAndRevokedAndExpired_ReturnsSuccessWithWarning()
    {
        using var certificate = CreateSelfSignedCertificate(DateTimeOffset.UtcNow.AddDays(-4), DateTimeOffset.UtcNow.AddDays(-1));
        using var resolvedCertificate = new ResolvedServerCertificate(certificate, new X509Certificate2Collection());

        var result = HttpsServerCertificateValidator.Validate(
            new ServerCertificateSettings { ValidationMode = CertificateValidationMode.AllowExpiredAndRevoked },
            resolvedCertificate,
            HostNames);

        Assert.True(result.IsSuccess);
        Assert.Contains(result.Warnings, warning => warning.Contains("not within its validity period", StringComparison.Ordinal));
    }

    [Fact]
    public void RefreshNow_WhenReplacementInvalid_KeepsLastKnownGood()
    {
        var now = DateTime.UtcNow;
        using var fixture = new TestCertificateFixture(now.AddDays(-1), now.AddDays(10));

        var settings = new Dictionary<string, string>
        {
            [ConfigurationConstants.HttpsServerCertificateSelectionModeKey] = nameof(CertificateSelectionMode.Path),
            [ConfigurationConstants.HttpsServerCertificatePathKey] = fixture.CertificatePath,
            [ConfigurationConstants.HttpsServerCertificateKeyPathKey] = fixture.KeyPath,
            [ConfigurationConstants.HttpsServerCertificateValidationModeKey] = nameof(CertificateValidationMode.AllowExpiredAndRevoked),
        };

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var logger = new TestLogger();

        using var runtimeState = new HttpsServerCertificateRuntimeState(configuration, HostNames, logger, utcNowProvider: () => now);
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
    public void RefreshNow_WhenStoreCertificateIsDeleted_KeepsLastKnownGood()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var certificate = CreateSelfSignedCertificate(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(10));
        using var storedCertificate = X509CertificateLoader.LoadPkcs12(
            certificate.Export(X509ContentType.Pfx),
            password: null,
            X509KeyStorageFlags.Exportable | X509KeyStorageFlags.PersistKeySet);
        using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadWrite);
        store.Add(storedCertificate);

        try
        {
            var settings = new Dictionary<string, string>
            {
                [ConfigurationConstants.HttpsServerCertificateSelectionModeKey] = nameof(CertificateSelectionMode.Store),
                [ConfigurationConstants.HttpsServerCertificateThumbprintKey] = storedCertificate.Thumbprint,
                [ConfigurationConstants.HttpsServerCertificateStoreNameKey] = nameof(StoreName.My),
                [ConfigurationConstants.HttpsServerCertificateStoreLocationKey] = nameof(StoreLocation.CurrentUser),
                [ConfigurationConstants.HttpsServerCertificateValidationModeKey] = nameof(CertificateValidationMode.AllowExpiredAndRevoked),
            };
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
            var logger = new TestLogger();
            using var runtimeState = new HttpsServerCertificateRuntimeState(configuration, HostNames, logger);

            runtimeState.RefreshNow("Startup");
            Assert.True(
                string.Equals(storedCertificate.Thumbprint, runtimeState.GetActiveCertificate()?.Thumbprint, StringComparison.OrdinalIgnoreCase),
                string.Join(Environment.NewLine, logger.Entries.Select(entry => entry.Message)));
            var activeCertificate = runtimeState.GetActiveCertificate();
            runtimeState.RefreshNow("PeriodicRetry");
            Assert.Same(activeCertificate, runtimeState.GetActiveCertificate());

            store.Remove(storedCertificate);
            runtimeState.RefreshNow("HttpsServerCertificateConfigChanged");

            Assert.Equal(storedCertificate.Thumbprint, runtimeState.GetActiveCertificate()?.Thumbprint);
            Assert.Contains(logger.Entries, entry => entry.Message.Contains("Serving last-known-good", StringComparison.Ordinal));
        }
        finally
        {
            store.Remove(storedCertificate);
        }
    }

    [Fact]
    public void RefreshNow_WhenLastKnownGoodExpiresInStrictMode_FailsClosed()
    {
        var now = DateTime.UtcNow;
        using var fixture = new TestCertificateFixture(now.AddDays(-4), now.AddDays(-1));

        var settings = new Dictionary<string, string>
        {
            [ConfigurationConstants.HttpsServerCertificateSelectionModeKey] = nameof(CertificateSelectionMode.Path),
            [ConfigurationConstants.HttpsServerCertificatePathKey] = fixture.CertificatePath,
            [ConfigurationConstants.HttpsServerCertificateKeyPathKey] = fixture.KeyPath,
            [ConfigurationConstants.HttpsServerCertificateValidationModeKey] = nameof(CertificateValidationMode.AllowExpiredAndRevoked),
        };

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var logger = new TestLogger();
        var currentUtcNow = now;

        using var runtimeState = new HttpsServerCertificateRuntimeState(configuration, HostNames, logger, utcNowProvider: () => currentUtcNow);
        runtimeState.RefreshNow("Startup");

        Assert.NotNull(runtimeState.GetActiveCertificate());

        configuration[ConfigurationConstants.HttpsServerCertificatePathKey] = Path.Combine(fixture.WorkingDirectory, "missing.pfx");
        configuration[ConfigurationConstants.HttpsServerCertificateValidationModeKey] = nameof(CertificateValidationMode.Strict);
        currentUtcNow = now.AddDays(2);

        runtimeState.RefreshNow("HttpsServerCertificateConfigChanged");

        Assert.Null(runtimeState.GetActiveCertificate());
        var criticalEvent = Assert.Single(logger.Entries.Where(entry => entry.Level == LogLevel.Critical));
        Assert.StartsWith("HttpsCertificateUnavailable:", criticalEvent.Message, StringComparison.Ordinal);
        Assert.True(criticalEvent.Message.Contains("NotTimeValid", StringComparison.Ordinal), criticalEvent.Message);
    }

    [Fact]
    public void RefreshNow_WhenNoValidCertificateThenValidCertificate_LogsRecovery()
    {
        var now = DateTime.UtcNow;
        using var fixture = new TestCertificateFixture(now.AddDays(-1), now.AddDays(10));

        var settings = new Dictionary<string, string>
        {
            [ConfigurationConstants.HttpsServerCertificateSelectionModeKey] = nameof(CertificateSelectionMode.Path),
            [ConfigurationConstants.HttpsServerCertificatePathKey] = Path.Combine(fixture.WorkingDirectory, "missing.pem"),
            [ConfigurationConstants.HttpsServerCertificateKeyPathKey] = Path.Combine(fixture.WorkingDirectory, "missing.key"),
            [ConfigurationConstants.HttpsServerCertificateValidationModeKey] = nameof(CertificateValidationMode.AllowExpiredAndRevoked),
        };

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var logger = new TestLogger();

        using var runtimeState = new HttpsServerCertificateRuntimeState(configuration, HostNames, logger, utcNowProvider: () => now);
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
            [ConfigurationConstants.HttpsServerCertificateSelectionModeKey] = nameof(CertificateSelectionMode.Path),
            [ConfigurationConstants.HttpsServerCertificatePathKey] = fixture.CertificatePath,
            [ConfigurationConstants.HttpsServerCertificateKeyPathKey] = fixture.KeyPath,
            [ConfigurationConstants.HttpsServerCertificateValidationModeKey] = nameof(CertificateValidationMode.AllowExpiredAndRevoked),
        };

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var logger = new TestLogger();

        using var runtimeState = new HttpsServerCertificateRuntimeState(configuration, HostNames, logger, utcNowProvider: () => now);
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
            [ConfigurationConstants.HttpsServerCertificateSelectionModeKey] = nameof(CertificateSelectionMode.Path),
            [ConfigurationConstants.HttpsServerCertificatePathKey] = fixture.CertificatePath,
            [ConfigurationConstants.HttpsServerCertificateKeyPathKey] = fixture.KeyPath,
            [ConfigurationConstants.HttpsServerCertificateValidationModeKey] = nameof(CertificateValidationMode.AllowExpiredAndRevoked),
        };

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var logger = new TestLogger();

        using var runtimeState = new HttpsServerCertificateRuntimeState(configuration, HostNames, logger, utcNowProvider: () => now);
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
            [ConfigurationConstants.HttpsServerCertificateSelectionModeKey] = nameof(CertificateSelectionMode.Path),
            [ConfigurationConstants.HttpsServerCertificatePathKey] = fixture.CertificatePath,
            [ConfigurationConstants.HttpsServerCertificateKeyPathKey] = fixture.KeyPath,
            [ConfigurationConstants.HttpsServerCertificateValidationModeKey] = nameof(CertificateValidationMode.AllowExpiredAndRevoked),
        };

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var logger = new TestLogger();

        using var runtimeState = new HttpsServerCertificateRuntimeState(configuration, HostNames, logger, utcNowProvider: () => now);
        runtimeState.RefreshNow("Startup");
        runtimeState.RefreshNow("HttpsServerCertificateConfigChanged");

        var expirationWarnings = logger.Entries.Where(entry => entry.Message.Contains("Certificate role AdapterEndpointCertificate (thumbprint", StringComparison.InvariantCulture)).ToList();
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
            [ConfigurationConstants.HttpsServerCertificateSelectionModeKey] = nameof(CertificateSelectionMode.Path),
            [ConfigurationConstants.HttpsServerCertificatePathKey] = fixture.CertificatePath,
            [ConfigurationConstants.HttpsServerCertificateKeyPathKey] = fixture.KeyPath,
            [ConfigurationConstants.HttpsServerCertificateValidationModeKey] = nameof(CertificateValidationMode.AllowExpiredAndRevoked),
        };

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var logger = new TestLogger();

        using var runtimeState = new HttpsServerCertificateRuntimeState(configuration, HostNames, logger, utcNowProvider: () => now);
        runtimeState.RefreshNow("Startup");
        runtimeState.RefreshNow("PeriodicRetry");

        var expiredWarnings = logger.Entries.Where(entry => entry.Message.Contains("HTTPS certificate warning for selection mode", StringComparison.InvariantCulture)
                                                            && entry.Message.Contains("not within its validity period", StringComparison.InvariantCultureIgnoreCase)).ToList();

        Assert.Single(expiredWarnings);
    }

    [Fact]
    public void Start_WhenCertificateConfigurationIsMissing_ThrowsAndLogsCriticalEvent()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection().Build();
        var logger = new TestLogger();
        using var runtimeState = new HttpsServerCertificateRuntimeState(configuration, HostNames, logger);

        Assert.Throws<HostInitializationException>(() => runtimeState.Start());
        Assert.Contains(logger.Entries, entry =>
            entry.Level == LogLevel.Critical
            && entry.Message.StartsWith("HttpsCertificateUnavailable:", StringComparison.Ordinal));
    }

    [Fact]
    public void Start_WhenSelectionModeIsInvalid_ThrowsInitializationException()
    {
        var settings = new Dictionary<string, string>
        {
            [ConfigurationConstants.HttpsServerCertificateSelectionModeKey] = "Bogus",
        };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        using var runtimeState = new HttpsServerCertificateRuntimeState(configuration, HostNames, new TestLogger());

        Assert.Throws<HostInitializationException>(() => runtimeState.Start());
    }

    [Fact]
    public void RefreshNow_WhenCertificateDirectoryIsMissing_FailsClosedWithoutThrowing()
    {
        var missingDirectory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "private");
        var settings = new Dictionary<string, string>
        {
            [ConfigurationConstants.HttpsServerCertificateSelectionModeKey] = "FilePath",
            [ConfigurationConstants.HttpsServerCertificatePathKey] = Path.Combine(missingDirectory, "server.pem"),
            [ConfigurationConstants.HttpsServerCertificateKeyPathKey] = Path.Combine(missingDirectory, "server.key"),
            [ConfigurationConstants.HttpsServerCertificateValidationModeKey] = nameof(CertificateValidationMode.AllowExpiredAndRevoked),
        };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var logger = new TestLogger();
        using var runtimeState = new HttpsServerCertificateRuntimeState(configuration, HostNames, logger);

        runtimeState.RefreshNow("Startup");

        Assert.Null(runtimeState.GetActiveCertificate());
        Assert.Contains(logger.Entries, entry =>
            entry.Level == LogLevel.Critical
            && entry.Message.StartsWith("HttpsCertificateUnavailable:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Start_ConfigurationReloadOnlyRefreshesWhenCertificateSelectorChanges()
    {
        var now = DateTime.UtcNow;
        using var fixture = new TestCertificateFixture(now.AddDays(-1), now.AddDays(10));
        var settings = new Dictionary<string, string>
        {
            [ConfigurationConstants.HttpsServerCertificateSelectionModeKey] = "Path",
            [ConfigurationConstants.HttpsServerCertificatePathKey] = fixture.CertificatePath,
            [ConfigurationConstants.HttpsServerCertificateKeyPathKey] = fixture.KeyPath,
            [ConfigurationConstants.HttpsServerCertificateValidationModeKey] = nameof(CertificateValidationMode.AllowExpiredAndRevoked),
        };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var logger = new TestLogger();
        using var runtimeState = new HttpsServerCertificateRuntimeState(configuration, HostNames, logger);

        runtimeState.Start();
        Assert.Single(logger.Entries.Where(entry => entry.Message.Contains("Server certificate loaded successfully", StringComparison.Ordinal)));

        configuration["UnrelatedSetting"] = "changed";
        configuration.Reload();
        await Task.Delay(TimeSpan.FromSeconds(6));
        Assert.Single(logger.Entries.Where(entry => entry.Message.Contains("Server certificate loaded successfully", StringComparison.Ordinal)));

        configuration[ConfigurationConstants.HttpsServerCertificatePathKey] = fixture.SecondCertificatePath;
        configuration[ConfigurationConstants.HttpsServerCertificateKeyPathKey] = fixture.SecondKeyPath;
        configuration.Reload();

        Assert.True(await WaitUntilAsync(
            () => logger.Entries.Count(entry => entry.Message.Contains("Server certificate loaded successfully", StringComparison.Ordinal)) == 2,
            TimeSpan.FromSeconds(15)));
    }

    [Fact]
    public async Task Start_WatchesKeyFileWhenItIsInAnotherDirectory()
    {
        var now = DateTime.UtcNow;
        using var fixture = new TestCertificateFixture(now.AddDays(-1), now.AddDays(10));
        var settings = new Dictionary<string, string>
        {
            [ConfigurationConstants.HttpsServerCertificateSelectionModeKey] = nameof(CertificateSelectionMode.Path),
            [ConfigurationConstants.HttpsServerCertificatePathKey] = fixture.CertificatePath,
            [ConfigurationConstants.HttpsServerCertificateKeyPathKey] = fixture.KeyPath,
            [ConfigurationConstants.HttpsServerCertificateValidationModeKey] = nameof(CertificateValidationMode.AllowExpiredAndRevoked),
        };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var logger = new TestLogger();
        using var runtimeState = new HttpsServerCertificateRuntimeState(configuration, HostNames, logger);

        runtimeState.Start();
        File.WriteAllText(fixture.KeyPath, File.ReadAllText(fixture.KeyPath));

        Assert.True(await WaitUntilAsync(
            () => logger.Entries.Count(entry => entry.Message.Contains("Server certificate loaded successfully", StringComparison.Ordinal)) == 2,
            TimeSpan.FromSeconds(15)));
    }

    [Fact]
    public async Task ActiveContext_CompletesTlsHandshake()
    {
        var now = DateTime.UtcNow;
        using var fixture = new TestCertificateFixture(now.AddDays(-1), now.AddDays(10));
        var settings = new Dictionary<string, string>
        {
            [ConfigurationConstants.HttpsServerCertificateSelectionModeKey] = nameof(CertificateSelectionMode.Path),
            [ConfigurationConstants.HttpsServerCertificatePathKey] = fixture.CertificatePath,
            [ConfigurationConstants.HttpsServerCertificateKeyPathKey] = fixture.KeyPath,
            [ConfigurationConstants.HttpsServerCertificateValidationModeKey] = nameof(CertificateValidationMode.AllowExpiredAndRevoked),
        };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        using var runtimeState = new HttpsServerCertificateRuntimeState(configuration, HostNames, new TestLogger());
        runtimeState.RefreshNow("Startup");

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var endpoint = (IPEndPoint)listener.LocalEndpoint;
        using var client = new TcpClient();
        var acceptTask = listener.AcceptTcpClientAsync();
        await client.ConnectAsync(IPAddress.Loopback, endpoint.Port);
        using var server = await acceptTask;
        using var serverStream = new SslStream(server.GetStream());
        using var clientStream = new SslStream(
            client.GetStream(),
            leaveInnerStreamOpen: false,
            (_, remoteCertificate, _, sslPolicyErrors) =>
                string.Equals(remoteCertificate?.GetCertHashString(), runtimeState.GetActiveCertificate()?.Thumbprint, StringComparison.OrdinalIgnoreCase)
                && sslPolicyErrors == SslPolicyErrors.RemoteCertificateChainErrors);

        await Task.WhenAll(
            serverStream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificateContext = runtimeState.GetActiveContext(),
            }),
            clientStream.AuthenticateAsClientAsync("AdapterFrameworkHostTest.example.com"));

        Assert.True(clientStream.IsAuthenticated);
    }

    [Fact]
    public async Task QueueCertificateRefresh_TwoChangesWithinDebounceWindow_ProduceSingleRefresh()
    {
        var now = DateTime.UtcNow;
        using var fixture = new TestCertificateFixture(now.AddDays(-1), now.AddDays(10));
        var settings = new Dictionary<string, string>
        {
            [ConfigurationConstants.HttpsServerCertificateSelectionModeKey] = nameof(CertificateSelectionMode.Path),
            [ConfigurationConstants.HttpsServerCertificatePathKey] = fixture.CertificatePath,
            [ConfigurationConstants.HttpsServerCertificateKeyPathKey] = fixture.KeyPath,
            [ConfigurationConstants.HttpsServerCertificateValidationModeKey] = nameof(CertificateValidationMode.AllowExpiredAndRevoked),
        };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var logger = new TestLogger();
        using var runtimeState = new HttpsServerCertificateRuntimeState(configuration, HostNames, logger, utcNowProvider: () => now);

        // "Startup" is not a debounced reason, so it does not count toward the debounce assertion.
        runtimeState.RefreshNow("Startup");
        Assert.Single(logger.Entries.Where(e => e.Message.Contains("Server certificate loaded successfully", StringComparison.Ordinal)));

        // Two debounced refreshes within the 5 s window.
        runtimeState.QueueCertificateRefresh("HttpsServerCertificateFileChanged");
        await Task.Delay(TimeSpan.FromMilliseconds(500));
        runtimeState.QueueCertificateRefresh("HttpsServerCertificateFileChanged");

        // After ~3 s, nothing should have refreshed yet (debounce is 5 s).
        await Task.Delay(TimeSpan.FromSeconds(3));
        Assert.Single(logger.Entries.Where(e => e.Message.Contains("Server certificate loaded successfully", StringComparison.Ordinal)));

        // After the window expires, exactly one refresh should have happened.
        Assert.True(await WaitUntilAsync(
            () => logger.Entries.Count(e => e.Message.Contains("Server certificate loaded successfully", StringComparison.Ordinal)) == 2,
            TimeSpan.FromSeconds(10)));

        // Give it extra time to ensure no *second* refresh is queued.
        await Task.Delay(TimeSpan.FromSeconds(1));
        Assert.Equal(2, logger.Entries.Count(e => e.Message.Contains("Server certificate loaded successfully", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task PeriodicRetryTimer_FiresRefresh()
    {
        var now = DateTime.UtcNow;
        using var fixture = new TestCertificateFixture(now.AddDays(-1), now.AddDays(10));
        var settings = new Dictionary<string, string>
        {
            [ConfigurationConstants.HttpsServerCertificateSelectionModeKey] = nameof(CertificateSelectionMode.Path),
            [ConfigurationConstants.HttpsServerCertificatePathKey] = fixture.CertificatePath,
            [ConfigurationConstants.HttpsServerCertificateKeyPathKey] = fixture.KeyPath,
            [ConfigurationConstants.HttpsServerCertificateValidationModeKey] = nameof(CertificateValidationMode.AllowExpiredAndRevoked),
        };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var logger = new TestLogger();
        using var runtimeState = new HttpsServerCertificateRuntimeState(
            configuration, HostNames, logger,
            utcNowProvider: () => now,
            configuredCertificateRetryInterval: TimeSpan.FromMilliseconds(200));

        runtimeState.Start();
        Assert.Single(logger.Entries.Where(e => e.Message.Contains("Server certificate loaded successfully", StringComparison.Ordinal)));

        Assert.True(await WaitUntilAsync(
            () => logger.Entries.Count(e => e.Message.Contains("Server certificate loaded successfully", StringComparison.Ordinal)) >= 2,
            TimeSpan.FromSeconds(5)));

        runtimeState.Dispose();
    }

    [Fact]
    public void ExpirationWarning_EachThresholdFiresExactlyOnce_AcrossRefreshes()
    {
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var notAfter = now.AddDays(30).AddHours(1);
        using var fixture = new TestCertificateFixture(now.AddDays(-1), notAfter);

        var settings = new Dictionary<string, string>
        {
            [ConfigurationConstants.HttpsServerCertificateSelectionModeKey] = nameof(CertificateSelectionMode.Path),
            [ConfigurationConstants.HttpsServerCertificatePathKey] = fixture.CertificatePath,
            [ConfigurationConstants.HttpsServerCertificateKeyPathKey] = fixture.KeyPath,
            [ConfigurationConstants.HttpsServerCertificateValidationModeKey] = nameof(CertificateValidationMode.AllowExpiredAndRevoked),
        };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var logger = new TestLogger();
        var currentNow = now;

        using var runtimeState = new HttpsServerCertificateRuntimeState(configuration, HostNames, logger, utcNowProvider: () => currentNow);

        // Cross 30.
        runtimeState.RefreshNow("Startup");
        Assert.Single(logger.Entries.Where(e => e.Message.Contains("threshold 30 days", StringComparison.Ordinal)));

        // Re-issue at 30 -> still only once.
        runtimeState.RefreshNow("HttpsServerCertificateConfigChanged");
        Assert.Single(logger.Entries.Where(e => e.Message.Contains("threshold 30 days", StringComparison.Ordinal)));

        // Advance to just inside 14 days.
        currentNow = now.AddDays(17); // 30 - 17 = 13 days remaining -> falls under 14, not 7
        runtimeState.RefreshNow("HttpsServerCertificateConfigChanged");
        Assert.Single(logger.Entries.Where(e => e.Message.Contains("threshold 14 days", StringComparison.Ordinal)));

        // Advance to just inside 7 days.
        currentNow = now.AddDays(24); // 30 - 24 = 6 days remaining -> falls under 7
        runtimeState.RefreshNow("HttpsServerCertificateConfigChanged");
        Assert.Single(logger.Entries.Where(e => e.Message.Contains("threshold 7 days", StringComparison.Ordinal)));

        // Advance to just inside 1 day.
        currentNow = now.AddDays(29); // 30 - 29 = 1 day remaining -> falls under 1
        runtimeState.RefreshNow("HttpsServerCertificateConfigChanged");
        Assert.Single(logger.Entries.Where(e => e.Message.Contains("threshold 1 days", StringComparison.Ordinal)));

        // Advance past expiry -> no warning (the method early-returns when remaining <= 0).
        currentNow = now.AddDays(31);
        runtimeState.RefreshNow("HttpsServerCertificateConfigChanged");
        Assert.Single(logger.Entries.Where(e => e.Message.Contains("threshold 1 days", StringComparison.Ordinal))); // unchanged
    }

    [Fact]
    public async Task RetiredCertificate_NotDisposedBeforeGracePeriod_DisposedAfter()
    {
        var now = DateTime.UtcNow;
        using var fixture = new TestCertificateFixture(now.AddDays(-1), now.AddDays(10));
        var settings = new Dictionary<string, string>
        {
            [ConfigurationConstants.HttpsServerCertificateSelectionModeKey] = nameof(CertificateSelectionMode.Path),
            [ConfigurationConstants.HttpsServerCertificatePathKey] = fixture.CertificatePath,
            [ConfigurationConstants.HttpsServerCertificateKeyPathKey] = fixture.KeyPath,
            [ConfigurationConstants.HttpsServerCertificateValidationModeKey] = nameof(CertificateValidationMode.AllowExpiredAndRevoked),
        };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var logger = new TestLogger();
        using var runtimeState = new HttpsServerCertificateRuntimeState(
            configuration, HostNames, logger,
            utcNowProvider: () => now,
            certificateRetirementGracePeriod: TimeSpan.FromMilliseconds(1000));

        runtimeState.RefreshNow("Startup");
        var first = runtimeState.GetActiveCertificate();
        Assert.NotNull(first);

        // Swap to the second certificate -> first becomes retired.
        configuration[ConfigurationConstants.HttpsServerCertificatePathKey] = fixture.SecondCertificatePath;
        configuration[ConfigurationConstants.HttpsServerCertificateKeyPathKey] = fixture.SecondKeyPath;
        runtimeState.RefreshNow("HttpsServerCertificateConfigChanged");

        // The retired list should contain exactly one generation.
        var retiredField = typeof(HttpsServerCertificateRuntimeState)
            .GetField("_retiredCertificates", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        var retired = (System.Collections.IList)retiredField!.GetValue(runtimeState)!;
        Assert.Single(retired);

        // Well before the grace period, the retired certificate is still usable (not disposed).
        var firstLeaf = (X509Certificate2)retired[0]!.GetType()
            .GetProperty("Certificate", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)!
            .GetValue(retired[0])!
            .GetType()
            .GetProperty("Leaf", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)!
            .GetValue(
                retired[0]!.GetType()
                    .GetProperty("Certificate", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                    .GetValue(retired[0])!);
        Assert.NotEqual(IntPtr.Zero, firstLeaf.Handle); 
        Assert.Equal(first.Thumbprint, firstLeaf.Thumbprint); // It's the one we retired

        // After the grace period, the retirement callback removes it from the list.
        Assert.True(await WaitUntilAsync(() => retired.Count == 0, TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task OnCertificateWatcherError_LogsWarningAndRecreatesWatcher()
    {
        var now = DateTime.UtcNow;
        using var fixture = new TestCertificateFixture(now.AddDays(-1), now.AddDays(10));
        var settings = new Dictionary<string, string>
        {
            [ConfigurationConstants.HttpsServerCertificateSelectionModeKey] = nameof(CertificateSelectionMode.Path),
            [ConfigurationConstants.HttpsServerCertificatePathKey] = fixture.CertificatePath,
            [ConfigurationConstants.HttpsServerCertificateKeyPathKey] = fixture.KeyPath,
            [ConfigurationConstants.HttpsServerCertificateValidationModeKey] = nameof(CertificateValidationMode.AllowExpiredAndRevoked),
        };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var logger = new TestLogger();
        using var runtimeState = new HttpsServerCertificateRuntimeState(configuration, HostNames, logger, utcNowProvider: () => now);

        runtimeState.Start();

        var watchersField = typeof(HttpsServerCertificateRuntimeState)
            .GetField("_certificateFileWatchers", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        var watchers = (System.Collections.IList)watchersField!.GetValue(runtimeState)!;
        Assert.True(watchers.Count > 0);

        // Capture the first watcher instance to verify it is disposed and replaced.
        var firstWatcher = watchers[0];

        // Invoke the private handler directly with a synthetic ErrorEventArgs.
        var onError = typeof(HttpsServerCertificateRuntimeState)
            .GetMethod("OnCertificateWatcherError", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        var errorArgs = new ErrorEventArgs(new IOException("Simulated watcher error."));
        onError!.Invoke(runtimeState, [firstWatcher, errorArgs]);

        // Should have logged a warning mentioning the watcher failure.
        Assert.Contains(logger.Entries, e =>
            e.Level == LogLevel.Warning
            && e.Message.Contains("HTTPS certificate file watcher failed", StringComparison.Ordinal));

        // Wait for the debounce to fire and the refresh to happen:
        Assert.True(await WaitUntilAsync(
            () => logger.Entries.Count(e => e.Message.Contains("Server certificate loaded successfully", StringComparison.Ordinal)) >= 2,
            TimeSpan.FromSeconds(15)));

        // Watchers should have been disposed and recreated: the list is non-empty again,
        // and the original instance is no longer the same reference.
        Assert.True(watchers.Count > 0);
        Assert.NotSame(firstWatcher, watchers[0]);
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return true;
            }

            await Task.Delay(100);
        }

        return condition();
    }

    private static X509Certificate2 CreateSelfSignedCertificate(DateTimeOffset notBefore, DateTimeOffset notAfter)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=AdapterFrameworkHostTest", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("AdapterFrameworkHostTest.example.com");
        request.CertificateExtensions.Add(san.Build());
        return request.CreateSelfSigned(notBefore, notAfter);
    }

    private sealed class TestCertificateFixture : IDisposable
    {
        public TestCertificateFixture(DateTime notBefore, DateTime notAfter)
        {
            WorkingDirectory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(WorkingDirectory);

            CertificatePath = Path.Combine(WorkingDirectory, "server.pem");
            KeyPath = Path.Combine(WorkingDirectory, "private", "server.key");
            Directory.CreateDirectory(Path.GetDirectoryName(KeyPath));
            var certificate = CreatePemCertificate(notBefore, notAfter, CertificatePath, KeyPath, out var thumbprint);
            FirstThumbprint = thumbprint;
            certificate.Dispose();

            SecondCertificatePath = Path.Combine(WorkingDirectory, "server2.pem");
            SecondKeyPath = Path.Combine(WorkingDirectory, "private", "server2.key");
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
            var san = new SubjectAlternativeNameBuilder();
            san.AddDnsName("AdapterFrameworkHostTest.example.com");
            request.CertificateExtensions.Add(san.Build());
            var certificate = request.CreateSelfSigned(notBefore, notAfter);

            File.WriteAllText(certificatePath, certificate.ExportCertificatePem());
            File.WriteAllText(keyPath, privateKey.ExportPkcs8PrivateKeyPem());

            thumbprint = certificate.Thumbprint;
            return certificate;
        }
    }

    private sealed class TestLogger : ILogger
    {
        public List<(LogLevel Level, EventId EventId, string Message)> Entries { get; } = [];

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
            Entries.Add((logLevel, eventId, formatter(state, exception)));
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
