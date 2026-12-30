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
using System.Net;
using Microsoft.Extensions.Configuration;
using AdapterFramework.Data.Framework.Host.Configuration;
using AdapterFramework.Data.Framework.Host.SystemMiddleware;
using Xunit;

namespace AdapterFramework.Data.Framework.Host.Tests.SystemMiddleware;

public class RequestProtectionOptions_Tests
{
    [Fact]
    public void Create_LoopbackDefaults_IncludeClientFacingHostName()
    {
        var configuration = new ConfigurationBuilder().Build();

        var options = RequestProtectionOptions.Create(configuration, IPAddress.Parse("127.0.0.1"), "adapter-host.local");

        Assert.Contains("localhost", options.AllowedHosts, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("127.0.0.1", options.AllowedHosts, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("adapter-host.local", options.AllowedHosts, StringComparer.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a host name !")]
    [InlineData("::1")]
    public void Create_InvalidAllowedHost_Throws(string invalidHost)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string>
            {
                [$"{ConfigurationConstants.ApplicationRequestOriginValidationAllowedHostsKey}:0"] = invalidHost,
            })
            .Build();

        var exception = Assert.Throws<InvalidOperationException>(() =>
            RequestProtectionOptions.Create(configuration, IPAddress.Parse("127.0.0.1"), "localhost"));

        Assert.Contains(ConfigurationConstants.ApplicationRequestOriginValidationAllowedHostsKey, exception.Message, StringComparison.Ordinal);
        Assert.Contains(string.IsNullOrEmpty(invalidHost) ? "<empty>" : invalidHost, exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("http://trusted.example.com")]
    [InlineData("https://trusted.example.com/path")]
    [InlineData("https://trusted.example.com?x=1")]
    public void Create_InvalidAllowedOrigin_Throws(string invalidOrigin)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string>
            {
                [$"{ConfigurationConstants.ApplicationCorsAllowedOriginsKey}:0"] = invalidOrigin,
            })
            .Build();

        var exception = Assert.Throws<InvalidOperationException>(() =>
            RequestProtectionOptions.Create(configuration, IPAddress.Parse("127.0.0.1"), "localhost"));

        Assert.Contains(ConfigurationConstants.ApplicationCorsAllowedOriginsKey, exception.Message, StringComparison.Ordinal);
        Assert.Contains(invalidOrigin, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Create_AllowedOriginsFromApplicationSettings_AreNormalized()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string>
            {
                [$"{ConfigurationConstants.ApplicationCorsAllowedOriginsKey}:0"] = "https://trusted.example.com/",
                [$"{ConfigurationConstants.ApplicationCorsAllowedOriginsKey}:1"] = "https://trusted.example.com:8443",
            })
            .Build();

        var options = RequestProtectionOptions.Create(configuration, IPAddress.Parse("127.0.0.1"), "localhost");

        Assert.Equal(2, options.AllowedOrigins.Count);
        Assert.Contains("https://trusted.example.com", options.AllowedOrigins, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("https://trusted.example.com:8443", options.AllowedOrigins, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void Create_AllowedOriginsFromJsonStringOverride_AreApplied()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string>
            {
                [ConfigurationConstants.ApplicationCorsAllowedOriginsKey] = "[\"https://ui.example.com\",\"https://ops.example.com\"]",
            })
            .Build();

        var options = RequestProtectionOptions.Create(configuration, IPAddress.Parse("127.0.0.1"), "localhost");

        Assert.Equal(2, options.AllowedOrigins.Count);
        Assert.Contains("https://ui.example.com", options.AllowedOrigins, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("https://ops.example.com", options.AllowedOrigins, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void Create_AllowedOriginsFromEmptyJsonStringOverride_ReturnsEmptyList()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string>
            {
                [ConfigurationConstants.ApplicationCorsAllowedOriginsKey] = "[]",
            })
            .Build();

        var options = RequestProtectionOptions.Create(configuration, IPAddress.Parse("127.0.0.1"), "localhost");

        Assert.Empty(options.AllowedOrigins);
    }

    [Fact]
    public void Create_AllowedHostsFromJsonStringOverride_AreApplied()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string>
            {
                [ConfigurationConstants.ApplicationRequestOriginValidationAllowedHostsKey] = "[\"localhost\",\"127.0.0.1\"]",
            })
            .Build();

        var options = RequestProtectionOptions.Create(configuration, IPAddress.Parse("127.0.0.1"), "localhost");

        Assert.Contains("localhost", options.AllowedHosts, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("127.0.0.1", options.AllowedHosts, StringComparer.OrdinalIgnoreCase);
    }
}
