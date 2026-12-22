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
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using AdapterFramework.Data.Framework.Host.SystemMiddleware;
using Xunit;

namespace AdapterFramework.Data.Framework.Host.Tests.SystemMiddleware;

public class RequestProtectionMiddleware_Tests
{
    [Fact]
    public async Task Invoke_ConfigurationRoute_MissingRequiredHeader_ReturnsForbidden()
    {
        var nextExecuted = false;
        var middleware = new RequestProtectionMiddleware(_ =>
        {
            nextExecuted = true;
            return Task.CompletedTask;
        }, CreateOptions());

        var context = new DefaultHttpContext();
        context.Request.Path = "/api/v1/Configuration/System";
        context.Request.Host = new HostString("localhost");

        await middleware.Invoke(context);

        Assert.False(nextExecuted);
        Assert.Equal(StatusCodes.Status403Forbidden, context.Response.StatusCode);
    }

    [Theory]
    [InlineData("null")]
    [InlineData(":::malformed:::")]
    public async Task Invoke_ConfigurationRoute_InvalidOrigin_ReturnsForbidden(string origin)
    {
        var nextExecuted = false;
        var middleware = new RequestProtectionMiddleware(_ =>
        {
            nextExecuted = true;
            return Task.CompletedTask;
        }, CreateOptions());

        var context = new DefaultHttpContext();
        context.Request.Path = "/api/v1/Configuration/System";
        context.Request.Host = new HostString("localhost");
        context.Request.Headers[RequestProtectionOptions.RequiredXRequestedWithHeaderName] = RequestProtectionOptions.RequiredXRequestedWithHeaderValue;
        context.Request.Headers["Origin"] = origin;

        await middleware.Invoke(context);

        Assert.False(nextExecuted);
        Assert.Equal(StatusCodes.Status403Forbidden, context.Response.StatusCode);
    }

    [Fact]
    public async Task Invoke_AddsDefaultContentSecurityPolicyHeader()
    {
        var middleware = new RequestProtectionMiddleware(_ => Task.CompletedTask, CreateOptions());

        var context = new DefaultHttpContext();
        context.Request.Path = "/health";

        await middleware.Invoke(context);

        Assert.Equal(RequestProtectionOptions.DefaultContentSecurityPolicy, context.Response.Headers["Content-Security-Policy"]);
    }

    [Fact]
    public async Task Invoke_ConfigurationRoute_ValidRequiredHeaderWithoutOrigin_Proceeds()
    {
        var nextExecuted = false;
        var middleware = new RequestProtectionMiddleware(_ =>
        {
            nextExecuted = true;
            return Task.CompletedTask;
        }, CreateOptions());

        var context = new DefaultHttpContext();
        context.Request.Path = "/api/v1/Configuration/System";
        context.Request.Host = new HostString("localhost");
        context.Request.Headers[RequestProtectionOptions.RequiredXRequestedWithHeaderName] = RequestProtectionOptions.RequiredXRequestedWithHeaderValue;

        await middleware.Invoke(context);

        Assert.True(nextExecuted);
    }

    [Fact]
    public async Task Invoke_ConfigurationRoute_OptionsWithoutRequiredHeader_Proceeds()
    {
        var nextExecuted = false;
        var middleware = new RequestProtectionMiddleware(_ =>
        {
            nextExecuted = true;
            return Task.CompletedTask;
        }, CreateOptions());

        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Options;
        context.Request.Path = "/api/v1/Configuration/System";
        context.Request.Host = new HostString("localhost");

        await middleware.Invoke(context);

        Assert.True(nextExecuted);
    }

    [Fact]
    public async Task Invoke_ConfigurationRoute_SameValidatedApiOrigin_Proceeds()
    {
        var nextExecuted = false;
        var middleware = new RequestProtectionMiddleware(_ =>
        {
            nextExecuted = true;
            return Task.CompletedTask;
        }, CreateOptions());

        var context = new DefaultHttpContext();
        context.Request.Path = "/api/v1/Configuration/System";
        context.Request.Scheme = "https";
        context.Request.Host = new HostString("localhost", 443);
        context.Request.Headers[RequestProtectionOptions.RequiredXRequestedWithHeaderName] = RequestProtectionOptions.RequiredXRequestedWithHeaderValue;
        context.Request.Headers["Origin"] = "https://localhost";

        await middleware.Invoke(context);

        Assert.True(nextExecuted);
    }

    [Fact]
    public async Task Invoke_ConfigurationRoute_ConfiguredAllowedOrigin_Proceeds()
    {
        var nextExecuted = false;
        var middleware = new RequestProtectionMiddleware(_ =>
        {
            nextExecuted = true;
            return Task.CompletedTask;
        }, CreateOptions(new Dictionary<string, string>
        {
            ["Cors:AllowedOrigins:0"] = "https://trusted.example.com",
        }));

        var context = new DefaultHttpContext();
        context.Request.Path = "/api/v1/Configuration/System";
        context.Request.Host = new HostString("localhost");
        context.Request.Headers[RequestProtectionOptions.RequiredXRequestedWithHeaderName] = RequestProtectionOptions.RequiredXRequestedWithHeaderValue;
        context.Request.Headers["Origin"] = "https://trusted.example.com";

        await middleware.Invoke(context);

        Assert.True(nextExecuted);
    }

    private static RequestProtectionOptions CreateOptions(Dictionary<string, string> values = null)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(values ?? new Dictionary<string, string>())
            .Build();

        return RequestProtectionOptions.Create(configuration, "127.0.0.1");
    }
}
