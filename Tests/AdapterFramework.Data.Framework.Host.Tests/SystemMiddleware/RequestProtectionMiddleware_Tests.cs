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
using System.Net;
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
    [InlineData("https://unapproved.example.com")]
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
    public async Task Invoke_ConfigurationRoute_UnapprovedHost_ReturnsBadRequest()
    {
        var nextExecuted = false;
        var middleware = new RequestProtectionMiddleware(_ =>
        {
            nextExecuted = true;
            return Task.CompletedTask;
        }, CreateOptions());

        var context = new DefaultHttpContext();
        context.Request.Path = "/api/v1/Configuration/System";
        context.Request.Host = new HostString("unapproved-host");

        await middleware.Invoke(context);

        Assert.False(nextExecuted);
        Assert.Equal(StatusCodes.Status400BadRequest, context.Response.StatusCode);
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
    public async Task Invoke_ConfigurationRoute_AllowlistedOriginWithExplicitTrailingSlash_ReturnsForbidden()
    {
        var nextExecuted = false;
        var middleware = new RequestProtectionMiddleware(_ =>
        {
            nextExecuted = true;
            return Task.CompletedTask;
        }, CreateOptions(new Dictionary<string, string>
        {
            ["ApplicationSettings:Cors:AllowedOrigins:0"] = "https://trusted.example.com",
        }));

        var context = new DefaultHttpContext();
        context.Request.Path = "/api/v1/Configuration/System";
        context.Request.Host = new HostString("localhost");
        context.Request.Headers[RequestProtectionOptions.RequiredXRequestedWithHeaderName] = RequestProtectionOptions.RequiredXRequestedWithHeaderValue;
        context.Request.Headers["Origin"] = "https://trusted.example.com/";

        await middleware.Invoke(context);

        Assert.False(nextExecuted);
        Assert.Equal(StatusCodes.Status403Forbidden, context.Response.StatusCode);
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
            ["ApplicationSettings:Cors:AllowedOrigins:0"] = "https://trusted.example.com",
        }));

        var context = new DefaultHttpContext();
        context.Request.Path = "/api/v1/Configuration/System";
        context.Request.Host = new HostString("localhost");
        context.Request.Headers[RequestProtectionOptions.RequiredXRequestedWithHeaderName] = RequestProtectionOptions.RequiredXRequestedWithHeaderValue;
        context.Request.Headers["Origin"] = "https://trusted.example.com";

        await middleware.Invoke(context);

        Assert.True(nextExecuted);
    }

    [Fact]
    public async Task Invoke_ConfigurationRoute_PreflightRequest_Proceeds()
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
        context.Request.Headers["Origin"] = "https://localhost";
        context.Request.Headers["Access-Control-Request-Method"] = "PUT";

        await middleware.Invoke(context);

        Assert.True(nextExecuted);
    }

    [Fact]
    public async Task Invoke_ConfigurationRoute_OptionsWithoutPreflightHeaders_IsRejected()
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

        Assert.False(nextExecuted);
        Assert.Equal(StatusCodes.Status403Forbidden, context.Response.StatusCode);
    }

    [Theory]
    [InlineData("https://trusted.example.com/path")]
    [InlineData("https://trusted.example.com?x=1")]
    [InlineData("https://trusted.example.com#frag")]
    [InlineData("http://trusted.example.com")]
    public async Task Invoke_ConfigurationRoute_OriginWithNonOriginComponents_IsRejected(string origin)
    {
        var nextExecuted = false;
        var middleware = new RequestProtectionMiddleware(_ =>
        {
            nextExecuted = true;
            return Task.CompletedTask;
        }, CreateOptions(new Dictionary<string, string>
        {
            ["ApplicationSettings:Cors:AllowedOrigins:0"] = "https://trusted.example.com",
        }));

        var context = new DefaultHttpContext();
        context.Request.Path = "/api/v1/Configuration/System";
        context.Request.Host = new HostString("localhost");
        context.Request.Headers[RequestProtectionOptions.RequiredXRequestedWithHeaderName] = RequestProtectionOptions.RequiredXRequestedWithHeaderValue;
        context.Request.Headers["Origin"] = origin;

        await middleware.Invoke(context);

        Assert.False(nextExecuted);
        Assert.Equal(StatusCodes.Status403Forbidden, context.Response.StatusCode);
    }

    private static RequestProtectionOptions CreateOptions(Dictionary<string, string> values = null)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(values ?? new Dictionary<string, string>())
            .Build();

        return RequestProtectionOptions.Create(configuration, IPAddress.Parse("127.0.0.1"), "localhost", () => new[] { "localhost", "127.0.0.1" });
    }
}
