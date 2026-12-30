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
using System.Globalization;
using System.Net;
using System.Security.Cryptography.X509Certificates;
using AdapterFramework.Data.Framework.Host.Configuration;
using AdapterFramework.Data.Framework.Host.Helpers;
using AdapterFramework.Data.Framework.Messages.Awaitable;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace AdapterFramework.Data.Framework.Host.Tests.Helpers;

/// <summary>
/// Tests how <see cref="EdgeSystemHelper"/> reads startup settings from the appsettings configuration.
/// </summary>
public class EdgeSystemHelper_Tests
{
    /// <summary>
    /// Verifies that the active awaitable scope limit falls back to the coordinator's default when appsettings doesn't set it.
    /// </summary>
    [Fact]
    public void GetMaxActiveAwaitableScopes_WhenNotSet_ReturnsDefault()
    {
        var configuration = CreateConfiguration(null);

        Assert.Equal(OmfAwaitableCoordinator.DefaultMaxActiveScopes, EdgeSystemHelper.GetMaxActiveAwaitableScopes(configuration));
    }

    /// <summary>
    /// Verifies that a positive limit set in appsettings is used as configured.
    /// </summary>
    [Theory]
    [InlineData("1", 1)]
    [InlineData("5000", 5000)]
    public void GetMaxActiveAwaitableScopes_WhenPositive_ReturnsConfiguredValue(string setting, int expected)
    {
        var configuration = CreateConfiguration(setting);

        Assert.Equal(expected, EdgeSystemHelper.GetMaxActiveAwaitableScopes(configuration));
    }

    /// <summary>
    /// Verifies that a limit below 1 fails startup with <see cref="ArgumentException"/> instead of creating a coordinator that rejects every scope.
    /// </summary>
    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    public void GetMaxActiveAwaitableScopes_WhenLessThanOne_Throws(string setting)
    {
        var configuration = CreateConfiguration(setting);

        Assert.Throws<ArgumentException>(() => EdgeSystemHelper.GetMaxActiveAwaitableScopes(configuration));
    }

    /// <summary>
    /// Verifies that missing BindAddress falls back to default.
    /// </summary>
    [Fact]
    public void GetBindAddress_WhenNotSet_ReturnsDefault()
    {
        var configuration = CreateConfiguration("1", bindAddress: null);

        Assert.Equal(IPAddress.Parse(ConfigurationConstants.DefaultBindAddress), EdgeSystemHelper.GetBindAddress(configuration));
    }

    /// <summary>
    /// Verifies that GetBindAddress returns parsed IPAddress for valid bind addresses.
    /// </summary>
    [Theory]
    [InlineData("0.0.0.0", "0.0.0.0")]
    [InlineData("127.0.0.1", "127.0.0.1")]
    [InlineData("192.168.1.100", "192.168.1.100")]
    public void GetBindAddress_WhenSet_ReturnsParsedValue(string bindAddress, string expectedResult)
    {
        var configuration = CreateConfiguration("1", bindAddress: bindAddress);
        IPAddress result = EdgeSystemHelper.GetBindAddress(configuration);

        Assert.Equal(expectedResult, result.ToString());
    }

    /// <summary>
    /// Verifies that invalid BindAddress throws.
    /// </summary>
    [Theory]
    [InlineData("::1")]
    [InlineData("1.2.3.4.5")]
    [InlineData("256.0.0.1")]
    public void GetBindAddress_InvalidAddresses_Throws(string bindAddress)
    {
        var configuration = CreateConfiguration("1", bindAddress: bindAddress);

        Assert.Throws<InvalidOperationException>(() => EdgeSystemHelper.GetBindAddress(configuration));
    }

    [Fact]
    public void GetBindAddress_HostNameResolvingSingleIpv4_ReturnsResolvedAddress()
    {
        var configuration = CreateConfiguration("1", bindAddress: "adapter-host");

        var result = EdgeSystemHelper.GetBindAddress(configuration, _ => new[]
        {
            IPAddress.Parse("10.1.2.3"),
        });

        Assert.Equal(IPAddress.Parse("10.1.2.3"), result);
    }

    [Fact]
    public void GetBindAddress_HostNameResolvingIpv6Only_Throws()
    {
        var configuration = CreateConfiguration("1", bindAddress: "adapter-host");

        var exception = Assert.Throws<InvalidOperationException>(() => EdgeSystemHelper.GetBindAddress(configuration, _ => new[]
        {
            IPAddress.Parse("::1"),
        }));

        Assert.Contains("resolved to no IPv4 addresses", exception.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// Valid https port number cases for GetHttpsPort.
    /// </summary>
    [Theory]
    [InlineData(ConfigurationConstants.MinPortNumber)]
    [InlineData(ConfigurationConstants.MaxPortNumber)]
    [InlineData(5656)]
    public void GetHttpsPort_ValidPortNumber_ReturnsConfiguredValue(int httpsPort)
    {
        var configuration = CreateConfiguration("1", "0.0.0.0", httpsPort: httpsPort);
        int result = EdgeSystemHelper.GetHttpsPort(configuration);

        Assert.Equal(httpsPort, result);
    }

    /// <summary>
    /// Invalid https port number cases for GetHttpsPort.
    /// </summary>
    [Theory]
    [InlineData(ConfigurationConstants.MinPortNumber - 1)]
    [InlineData(ConfigurationConstants.MaxPortNumber + 1)]
    public void GetHttpsPort_InvalidPortNumber_Throws(int httpsPort)
    {
        var configuration = CreateConfiguration("1", "0.0.0.0", httpsPort: httpsPort);

        Assert.Throws<InvalidOperationException>(() => EdgeSystemHelper.GetHttpsPort(configuration));
    }

    [Fact]
    public void GetServerCertificateSettings_FieldsOmitted_UsesDefaults()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string>
            {
                [ConfigurationConstants.ApplicationHttpsSettingsKey + ":ServerCertificate:Thumbprint"] = "81A8910388C258B611FAF5602BD67F8460D6D1C7",
            })
            .Build();

        var settings = EdgeSystemHelper.GetServerCertificateSettings(configuration);

        Assert.Equal(CertificateSelectionMode.Store, settings.SelectionMode);
        Assert.Equal(StoreName.My, settings.StoreName);
        Assert.Equal(StoreLocation.LocalMachine, settings.StoreLocation);
        Assert.Equal(CertificateValidationMode.AllowExpiredAndRevoked, settings.ValidationMode);
    }

    [Fact]
    public void GetServerCertificateSettings_EnumNames_Bind()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string>
            {
                [ConfigurationConstants.ApplicationHttpsSettingsKey + ":ServerCertificate:SelectionMode"] = "path",
                [ConfigurationConstants.ApplicationHttpsSettingsKey + ":ServerCertificate:StoreLocation"] = "CurrentUser",
                [ConfigurationConstants.ApplicationHttpsSettingsKey + ":ServerCertificate:ValidationMode"] = "Strict",
            })
            .Build();

        var settings = EdgeSystemHelper.GetServerCertificateSettings(configuration);

        Assert.Equal(CertificateSelectionMode.Path, settings.SelectionMode);
        Assert.Equal(StoreLocation.CurrentUser, settings.StoreLocation);
        Assert.Equal(CertificateValidationMode.Strict, settings.ValidationMode);
    }

    [Fact]
    public void GetHstsSettings_SectionMissing_UsesDefaults()
    {
        var settings = EdgeSystemHelper.GetHstsSettings(new ConfigurationBuilder().Build());

        Assert.True(settings.Enabled);
        Assert.Equal(1, settings.MaxAgeDays);
        Assert.False(settings.IncludeSubDomains);
        Assert.False(settings.Preload);
    }

    [Fact]
    public void GetHstsSettings_ValuesConfigured_Bind()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string>
            {
                [ConfigurationConstants.ApplicationHstsSettingsKey + ":Enabled"] = "false",
                [ConfigurationConstants.HstsMaxAgeDaysKey] = "365",
                [ConfigurationConstants.ApplicationHstsSettingsKey + ":IncludeSubDomains"] = "true",
                [ConfigurationConstants.ApplicationHstsSettingsKey + ":Preload"] = "true",
            })
            .Build();

        var settings = EdgeSystemHelper.GetHstsSettings(configuration);

        Assert.False(settings.Enabled);
        Assert.Equal(365, settings.MaxAgeDays);
        Assert.True(settings.IncludeSubDomains);
        Assert.True(settings.Preload);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("36501")]
    [InlineData("10675200")]
    [InlineData("2147483647")]
    public void GetHstsSettings_MaxAgeDaysOutOfRange_Throws(string maxAgeDays)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string> { [ConfigurationConstants.HstsMaxAgeDaysKey] = maxAgeDays })
            .Build();

        var exception = Assert.Throws<InvalidOperationException>(() => EdgeSystemHelper.GetHstsSettings(configuration));
        Assert.Contains(ConfigurationConstants.HstsMaxAgeDaysKey, exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(ConfigurationConstants.MaxHstsMaxAgeDays)]
    public void GetHstsSettings_MaxAgeDaysAtLimits_Accepted(int maxAgeDays)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string> { [ConfigurationConstants.HstsMaxAgeDaysKey] = maxAgeDays.ToString(CultureInfo.InvariantCulture) })
            .Build();

        Assert.Equal(maxAgeDays, EdgeSystemHelper.GetHstsSettings(configuration).MaxAgeDays);
    }

    [Theory]
    [InlineData("MaxAgeDay", "365")]
    [InlineData("Enable", "false")]
    public void GetHstsSettings_UnknownKey_Throws(string key, string value)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string> { [ConfigurationConstants.ApplicationHstsSettingsKey + ":" + key] = value })
            .Build();

        var exception = Assert.Throws<InvalidOperationException>(() => EdgeSystemHelper.GetHstsSettings(configuration));
        Assert.Contains(ConfigurationConstants.ApplicationHstsSettingsKey, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void GetHstsSettings_UnreadableValue_Throws()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string> { [ConfigurationConstants.ApplicationHstsSettingsKey + ":Enabled"] = "yes" })
            .Build();

        Assert.Throws<InvalidOperationException>(() => EdgeSystemHelper.GetHstsSettings(configuration));
    }

    [Fact]
    public void GetHstsSettings_KeysDifferentCase_Bind()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string> { [ConfigurationConstants.ApplicationHstsSettingsKey + ":maxagedays"] = "7" })
            .Build();

        Assert.Equal(7, EdgeSystemHelper.GetHstsSettings(configuration).MaxAgeDays);
    }

    private static IConfiguration CreateConfiguration(string maxActiveScopes, string bindAddress = "0.0.0.0", int httpsPort = 5590) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string>
            {
                [ConfigurationConstants.MaxActiveAwaitableScopesKey] = maxActiveScopes,
                [ConfigurationConstants.ApplicationBindAddressKey] = bindAddress,
                [ConfigurationConstants.ApplicationPortKey] = httpsPort.ToString(CultureInfo.InvariantCulture),
            })
            .Build();
}
