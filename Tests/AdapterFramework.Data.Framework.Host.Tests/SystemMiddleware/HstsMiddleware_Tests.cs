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
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;
using AdapterFramework.Data.Framework.Host.Configuration;
using Xunit;

namespace AdapterFramework.Data.Framework.Host.Tests.SystemMiddleware;

public class HstsMiddleware_Tests
{
    private const string RemoteHost = "adapter01.corp.example.com";

    [Fact]
    public async Task UseHstsMiddleware_DefaultSettings_RemoteHttpsRequest_SendsOneDayMaxAge()
    {
        var headers = await InvokePipelineAsync(new HstsSettings(), RemoteHost);

        Assert.Equal("max-age=86400", headers[HeaderNames.StrictTransportSecurity]);
    }

    [Fact]
    public async Task UseHstsMiddleware_AllOptionsSet_SendsConfiguredValue()
    {
        var settings = new HstsSettings { MaxAgeDays = 365, IncludeSubDomains = true, Preload = true };

        var headers = await InvokePipelineAsync(settings, RemoteHost);

        Assert.Equal("max-age=31536000; includeSubDomains; preload", headers[HeaderNames.StrictTransportSecurity]);
    }

    [Fact]
    public async Task UseHstsMiddleware_MaxAllowedMaxAge_SendsHeader()
    {
        var headers = await InvokePipelineAsync(new HstsSettings { MaxAgeDays = 36500 }, RemoteHost);

        Assert.Equal("max-age=3153600000", headers[HeaderNames.StrictTransportSecurity]);
    }

    [Theory]
    [InlineData("localhost")]
    [InlineData("127.0.0.1")]
    [InlineData("[::1]")]
    public async Task UseHstsMiddleware_LoopbackHost_NoHeader(string host)
    {
        var headers = await InvokePipelineAsync(new HstsSettings(), host);

        Assert.False(headers.ContainsKey(HeaderNames.StrictTransportSecurity));
    }

    [Fact]
    public async Task UseHstsMiddleware_Disabled_NoHeader()
    {
        var headers = await InvokePipelineAsync(new HstsSettings { Enabled = false }, RemoteHost);

        Assert.False(headers.ContainsKey(HeaderNames.StrictTransportSecurity));
    }

    [Fact]
    public async Task UseHstsMiddleware_PlainHttpRequest_NoHeader()
    {
        var headers = await InvokePipelineAsync(new HstsSettings(), RemoteHost, scheme: "http");

        Assert.False(headers.ContainsKey(HeaderNames.StrictTransportSecurity));
    }

    private static async Task<IHeaderDictionary> InvokePipelineAsync(HstsSettings settings, string host, string scheme = "https")
    {
        await using var serviceProvider = new ServiceCollection()
            .AddLogging()
            .AddHstsFromSettings(settings)
            .BuildServiceProvider();

        var app = new ApplicationBuilder(serviceProvider);
        app.UseHstsMiddleware(settings);
        app.Run(_ => Task.CompletedTask);

        var context = new DefaultHttpContext { RequestServices = serviceProvider };
        context.Request.Scheme = scheme;
        context.Request.Host = new HostString(host, 5590);

        await app.Build()(context);

        return context.Response.Headers;
    }
}
