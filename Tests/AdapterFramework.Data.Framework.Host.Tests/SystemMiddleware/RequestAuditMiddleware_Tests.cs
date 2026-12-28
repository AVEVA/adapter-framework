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
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.Versioning;
using System.Security.Claims;
using System.Security.Principal;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication.Negotiate;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using AdapterFramework.Data.Framework.Abstractions.Administration;
using AdapterFramework.Data.Framework.Abstractions.Configuration;
using AdapterFramework.Data.Framework.Abstractions.Constants;
using AdapterFramework.Data.Framework.Host.Administration;
using AdapterFramework.Data.Framework.Host.Authentication;
using AdapterFramework.Data.Framework.Host.SystemMiddleware;
using AdapterFramework.Data.Framework.Host.Tests.Helpers;
using AdapterFramework.Data.Framework.Logger;
using AdapterFramework.Data.Framework.Registry;
using Xunit;

namespace AdapterFramework.Data.Framework.Host.Tests.SystemMiddleware;

public class RequestAuditMiddleware_Tests : IClassFixture<RequestAuditTestFixture>
{
    private const string AuditRecordMarker = "RequestAudit Subject=";
    private const string NegotiateDenialReason = "not a member of local group 'Adapter Admins' (S-1-5-32-544)";
    private readonly RequestAuditTestFixture _fixture;

    public RequestAuditMiddleware_Tests(RequestAuditTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    public async Task InvokeAsync_MutatingMethod_WritesOneSucceededRecord(string method)
    {
        var record = await SendAndGetAuditRecordAsync(
            _fixture.DebugHost,
            new HttpMethod(method),
            "/responses/success",
            HttpStatusCode.NoContent);

        Assert.Contains("[Information]", record, StringComparison.Ordinal);
        Assert.Contains($"Method={method}", record, StringComparison.Ordinal);
        Assert.Contains("StatusCode=204 Outcome=Succeeded", record, StringComparison.Ordinal);
        Assert.DoesNotContain(" Facet=", record, StringComparison.Ordinal);
        Assert.DoesNotContain(" Function=", record, StringComparison.Ordinal);
        Assert.DoesNotContain(" Operation=", record, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InvokeAsync_PostToComponentRoute_WritesSanitizedSystemAuditRecord()
    {
        var record = await SendAndGetAuditRecordAsync(
            _fixture.DebugHost,
            HttpMethod.Post,
            "/api/v1/Administration/adapter%0D%0A01/test?data=query-canary",
            HttpStatusCode.NoContent);

        Assert.Contains("[Information]", record, StringComparison.Ordinal);
        Assert.Contains("Subject=anonymous SubjectSid=(null) Mechanism=(null) RemoteIp=127.0.0.1 Method=POST", record, StringComparison.Ordinal);
        Assert.Contains("RouteTemplate=api/v1/Administration/{componentId}/{function} ComponentId=adapter01", record, StringComparison.Ordinal);
        Assert.Contains(" Function=test", record, StringComparison.Ordinal);
        Assert.Matches("DurationMs=\\d+(\\.\\d+)? TraceId=[^ ]+", record);
    }

    [Theory]
    [InlineData("/api/v1/Configuration/adapter01/Log%0D%0Aging/id-canary", " Facet=Logging")]
    [InlineData("/api/v1/Management/Secrets/id-canary", " Facet=Secrets")]
    [InlineData("/api/v1/Administration/adapter01/re%0D%0Aset", " Function=reset")]
    [InlineData("/api/v1/Configuration/adapter01/dataSelection/se%0D%0Alect", " Operation=select")]
    public async Task InvokeAsync_DeniedRoute_RecordsAllowedSanitizedRouteValues(
        string path,
        string expectedField)
    {
        await using var host = await RequestAuditTestHost.StartAsync(
            LogLevel.Debug,
            denyAuditRoute: true);

        var method = path.Contains("/Administration/", StringComparison.Ordinal) ||
                     path.Contains("/dataSelection/", StringComparison.Ordinal)
            ? HttpMethod.Post
            : HttpMethod.Put;
        var record = await SendAndGetAuditRecordAsync(host, method, path, HttpStatusCode.Forbidden);

        Assert.Contains(expectedField, record, StringComparison.Ordinal);
        Assert.DoesNotContain("id-canary", record, StringComparison.Ordinal);
        Assert.DoesNotContain('\r', record);
        Assert.DoesNotContain('\n', record);
    }

    [Fact]
    public async Task InvokeAsync_FacetRoute_WritesAllowedFieldsToSystemLog()
    {
        await using var host = await RequestAuditTestHost.StartAsync(
            LogLevel.Debug,
            useFileLogger: true,
            denyAuditRoute: true);
        var traceId = await host.SendAsync(
            HttpMethod.Put,
            "/api/v1/Configuration/adapter01/Logging/id-canary",
            HttpStatusCode.Forbidden);
        await host.StopAsync();

        var record = await host.GetAuditRecordAsync(traceId);
        Assert.Contains("Facet=\"Logging\"", record, StringComparison.Ordinal);
        Assert.DoesNotContain("id-canary", record, StringComparison.Ordinal);
        Assert.DoesNotContain("Function=", record, StringComparison.Ordinal);
        Assert.DoesNotContain("Operation=", record, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InvokeAsync_PostToComponentRoute_WritesSystemLogWithoutCallerCanaries()
    {
        await using var host = await RequestAuditTestHost.StartAsync(LogLevel.Debug, useFileLogger: true);
        var traceId = await host.SendAsync(
            HttpMethod.Post,
            "/api/v1/Administration/adapter%0D%0A01/test?data=query-canary",
            HttpStatusCode.NoContent,
            request =>
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "header-canary");
                request.Content = new StringContent("body-canary");
            });
        var deniedTraceId = await host.SendAsync(
            HttpMethod.Put,
            "/responses/denied",
            HttpStatusCode.Forbidden);
        var bodyTraceId = await host.SendAsync(
            HttpMethod.Post,
            "/responses/body",
            HttpStatusCode.OK,
            expectedResponseBody: "response-canary");
        await host.StopAsync();
        var record = await host.GetAuditRecordAsync(traceId);
        var deniedRecord = await host.GetAuditRecordAsync(deniedTraceId);
        var bodyRecord = await host.GetAuditRecordAsync(bodyTraceId);
        var allLines = await host.ReadLogLinesAsync();

        Assert.Contains("RequestAudit", record, StringComparison.Ordinal);
        Assert.Contains("ComponentId=\"adapter01\"", record, StringComparison.Ordinal);
        Assert.Contains("[Warning]", deniedRecord, StringComparison.Ordinal);
        Assert.Contains("StatusCode=403", deniedRecord, StringComparison.Ordinal);
        Assert.Contains("Outcome=\"Denied\"", deniedRecord, StringComparison.Ordinal);
        Assert.Contains("Outcome=\"Succeeded\"", bodyRecord, StringComparison.Ordinal);
        Assert.DoesNotContain(allLines, line => line.Contains("-canary", StringComparison.Ordinal));
    }

    [Fact]
    public async Task InvokeAsync_ForbiddenComponentRoute_CapturesRouteBeforeAuthorization()
    {
        await using var host = await RequestAuditTestHost.StartAsync(
            LogLevel.Debug,
            denyAuditRoute: true);

        var record = await SendAndGetAuditRecordAsync(
            host,
            HttpMethod.Post,
            "/api/v1/Administration/adapter%0D%0A01/test",
            HttpStatusCode.Forbidden);

        Assert.Contains("RouteTemplate=api/v1/Administration/{componentId}/{function} ComponentId=adapter01", record, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InvokeAsync_UnauthenticatedResponse_WritesWarningRecord()
    {
        var record = await SendAndGetAuditRecordAsync(
            _fixture.DebugHost,
            HttpMethod.Put,
            "/responses/unauthenticated",
            HttpStatusCode.Unauthorized);

        Assert.Contains("[Warning]", record, StringComparison.Ordinal);
        Assert.Contains("StatusCode=401 Outcome=Unauthenticated", record, StringComparison.Ordinal);
        Assert.Contains("Reason=Authentication required or failed", record, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InvokeAsync_ForbiddenResponse_WritesWarningRecord()
    {
        var record = await SendAndGetAuditRecordAsync(
            _fixture.WarningHost,
            HttpMethod.Patch,
            "/responses/denied",
            HttpStatusCode.Forbidden);

        Assert.Contains("[Warning]", record, StringComparison.Ordinal);
        Assert.Contains("StatusCode=403 Outcome=Denied", record, StringComparison.Ordinal);
        Assert.Contains("Reason=Request forbidden", record, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InvokeAsync_NotFoundResponse_WritesFailedRecord()
    {
        var record = await SendAndGetAuditRecordAsync(
            _fixture.DebugHost,
            HttpMethod.Delete,
            "/responses/not-found",
            HttpStatusCode.NotFound);

        Assert.Contains("RouteTemplate=(null) ComponentId=(null) StatusCode=404 Outcome=Failed", record, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InvokeAsync_UnhandledException_WritesFailedRecord()
    {
        var record = await SendAndGetAuditRecordAsync(
            _fixture.DebugHost,
            HttpMethod.Put,
            "/responses/error",
            HttpStatusCode.InternalServerError);

        Assert.Contains("StatusCode=500 Outcome=Failed", record, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("HEAD")]
    [InlineData("OPTIONS")]
    public async Task InvokeAsync_NonMutatingMethod_WritesNoAuditRecord(string method)
    {
        var traceId = await _fixture.DebugHost.SendAsync(
            new HttpMethod(method),
            "/unmatched",
            HttpStatusCode.NotFound);

        await _fixture.DebugHost.AssertNoAuditRecordAsync(traceId);
    }

    [Fact]
    public async Task InvokeAsync_InformationBelowMinimumLogLevel_WritesNoAuditRecord()
    {
        var traceId = await _fixture.WarningHost.SendAsync(
            HttpMethod.Put,
            "/responses/success",
            HttpStatusCode.NoContent);

        await _fixture.WarningHost.AssertNoAuditRecordAsync(traceId);
    }

    [Fact]
    public async Task InvokeAsync_AuthenticatedPrincipal_RecordsResolvedSubject()
    {
        var record = await SendAndGetAuditRecordAsync(
            _fixture.DebugHost,
            HttpMethod.Put,
            "/authentication/allowed",
            HttpStatusCode.NoContent);

        Assert.Contains("Subject=DOMAIN\\user SubjectSid=S-1-5-21-1 Mechanism=Kerberos", record, StringComparison.Ordinal);
        Assert.DoesNotContain("claim-canary", record, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InvokeAsync_ForbiddenAuthenticatedPrincipal_RecordsReason()
    {
        var record = await SendAndGetAuditRecordAsync(
            _fixture.DebugHost,
            HttpMethod.Put,
            "/authentication/denied",
            HttpStatusCode.Forbidden);

        Assert.Contains("[Warning]", record, StringComparison.Ordinal);
        Assert.Contains("StatusCode=403 Outcome=Denied", record, StringComparison.Ordinal);
        Assert.Contains("Reason=not a member of local group 'Adapter Admins' (S-1-5-32-544)forged", record, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InvokeAsync_IntermediateAuthenticationChallenge_WritesNoAuditRecord()
    {
        var traceId = await _fixture.DebugHost.SendAsync(
            HttpMethod.Put,
            "/authentication/challenge",
            HttpStatusCode.Unauthorized);

        await _fixture.DebugHost.AssertNoAuditRecordAsync(traceId);
    }

    [Fact]
    public async Task InvokeAsync_UnrecognizedAuthenticatedPrincipal_RecordsUnknownSubject()
    {
        var record = await SendAndGetAuditRecordAsync(
            _fixture.DebugHost,
            HttpMethod.Put,
            "/authentication/unrecognized",
            HttpStatusCode.NoContent);

        Assert.Contains("Subject=unknown SubjectSid=(null) Mechanism=(null)", record, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/responses/success", "anonymous")]
    [InlineData("/authentication/allowed", "unknown")]
    public async Task InvokeAsync_NoResolver_RecordsAnonymousOrUnknownSubject(string path, string expectedSubject)
    {
        await using var host = await RequestAuditTestHost.StartAsync(
            LogLevel.Debug, registerSubjectResolver: false);

        var record = await SendAndGetAuditRecordAsync(host, HttpMethod.Put, path, HttpStatusCode.NoContent);

        Assert.Contains($"Subject={expectedSubject} SubjectSid=(null) Mechanism=(null)", record, StringComparison.Ordinal);
        Assert.DoesNotContain("claim-canary", record, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InvokeAsync_SubjectResolverThrows_WritesAuditRecordAndWarning()
    {
        var traceId = await _fixture.DebugHost.SendAsync(
            HttpMethod.Put,
            "/authentication/resolver-failure",
            HttpStatusCode.NoContent);

        var record = await _fixture.DebugHost.GetAuditRecordAsync(traceId);
        var messages = await _fixture.DebugHost.ReadLogLinesAsync();

        Assert.Contains("Subject=unknown SubjectSid=(null) Mechanism=(null)", record, StringComparison.Ordinal);
        Assert.Contains(messages, message =>
            message.Contains("[Warning]", StringComparison.Ordinal) &&
            message.Contains("failed with InvalidOperationException", StringComparison.Ordinal) &&
            message.Contains($"trace {traceId}", StringComparison.Ordinal));
        Assert.Equal("InvalidOperationException", _fixture.DebugHost.GetLogField(traceId, "FailureType"));
        Assert.DoesNotContain(messages, message => message.Contains("resolver-exception-canary", StringComparison.Ordinal));
    }

    [WindowsFact]
    [SupportedOSPlatform("windows")]
    public async Task InvokeAsync_NegotiateChallengeWithoutCredentials_WritesNoAuditRecord()
    {
        var lines = await SendNegotiateAsync(isMember: true, useDefaultCredentials: false, HttpStatusCode.Unauthorized);

        Assert.DoesNotContain(lines, line => line.Contains(AuditRecordMarker, StringComparison.Ordinal));
    }

    [WindowsTheory]
    [SupportedOSPlatform("windows")]
    [InlineData(true, HttpStatusCode.NoContent, "[Information]", "Outcome=\"Succeeded\"")]
    [InlineData(false, HttpStatusCode.Forbidden, "[Warning]", "Outcome=\"Denied\"")]
    public async Task InvokeAsync_NegotiateHandshakeWithWindowsCredentials_WritesOneRecordWithWindowsSubject(
        bool isMember,
        HttpStatusCode expectedStatus,
        string expectedLevel,
        string expectedOutcome)
    {
        var lines = await SendNegotiateAsync(isMember, useDefaultCredentials: true, expectedStatus);

        var record = Assert.Single(lines, line => line.Contains(AuditRecordMarker, StringComparison.Ordinal));
        using var identity = WindowsIdentity.GetCurrent();
        Assert.Contains(expectedLevel, record, StringComparison.Ordinal);
        Assert.Contains(expectedOutcome, record, StringComparison.Ordinal);
        Assert.Matches(
            $"Subject=\"{Regex.Escape(identity.Name).Replace(@"\\", @"\\{1,2}", StringComparison.Ordinal)}\"",
            record);
        Assert.Contains($"SubjectSid=\"{identity.User!.Value}\"", record, StringComparison.Ordinal);
        Assert.Matches("Mechanism=\"(Kerberos|NTLM)\"", record);
        Assert.Contains("config/{componentId}\" ComponentId=\"adapter01\"", record, StringComparison.Ordinal);
        Assert.DoesNotContain(lines, line => line.Contains("[Warning] Request audit subject resolver", StringComparison.Ordinal));
        if (!isMember)
        {
            Assert.Contains(NegotiateDenialReason, record, StringComparison.Ordinal);
        }

        Assert.DoesNotContain(lines, line => line.Contains("Negotiate ", StringComparison.Ordinal));
    }

    private static async Task<string> SendAndGetAuditRecordAsync(
        RequestAuditTestHost host,
        HttpMethod method,
        string path,
        HttpStatusCode expectedStatus)
    {
        var traceId = await host.SendAsync(method, path, expectedStatus);
        return await host.GetAuditRecordAsync(traceId);
    }

    /// <summary>
    /// Sends one PUT through the real Negotiate handler over loopback and returns the System log lines.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static async Task<string[]> SendNegotiateAsync(bool isMember, bool useDefaultCredentials, HttpStatusCode expectedStatus)
    {
        var logDirectory = Directory.CreateTempSubdirectory();
        try
        {
            var logger = new DataFrameworkLogger(
                EdgeSystemConstants.SystemLogSourceName,
                new LoggerConfiguration { LogLevel = LogLevel.Debug },
                logDirectory.FullName + Path.DirectorySeparatorChar);
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
            builder.Services.AddSingleton<ILogger>(logger);
            builder.Services.AddSingleton<IRequestAuditLogger>(logger);
            builder.Services.AddSingleton<IRequestAuditSubjectResolver, WindowsRequestAuditSubjectResolver>();
            builder.Services.AddSingleton<IGroupMembershipEvaluator>(new StubGroupMembershipEvaluator(isMember));
            builder.Services.AddSingleton<IAuthorizationHandler, AccessAdapterAuthorizationHandler>();
            builder.Services
                .AddAuthentication(NegotiateDefaults.AuthenticationScheme)
                .AddNegotiate(options =>
                {
                    options.PersistKerberosCredentials = false;
                    options.PersistNtlmCredentials = false;
                    options.Events.OnAuthenticationFailed = context =>
                        WindowsRequestAuditSubjectResolver.RecordAuthenticationFailure(context.HttpContext);
                });
            builder.Services.AddAuthorization(options => options.FallbackPolicy = Startup.CreateAccessAdapterPolicy());

            await using var app = builder.Build();
            app.UseRequestAuditMiddleware();
            app.UseRouting();
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapPut("/config/{componentId}", () => Results.NoContent());
            await app.StartAsync();

            using (var handler = new SocketsHttpHandler { UseProxy = false })
            {
                if (useDefaultCredentials)
                {
                    handler.Credentials = CredentialCache.DefaultCredentials;
                }

                using var client = new HttpClient(handler) { BaseAddress = new Uri(app.Urls.Single()) };
                using var response = await client.PutAsync(new Uri("/config/adapter01", UriKind.Relative), content: null);
                Assert.Equal(expectedStatus, response.StatusCode);
            }

            await app.StopAsync();
            logger.Dispose();
            var files = logDirectory.GetFiles("System-*.txt");
            var contents = await Task.WhenAll(files.Select(file => File.ReadAllLinesAsync(file.FullName)));
            return contents.SelectMany(lines => lines).ToArray();
        }
        finally
        {
            logDirectory.Delete(recursive: true);
        }
    }

    private sealed class StubGroupMembershipEvaluator : IGroupMembershipEvaluator
    {
        private readonly bool _isMember;

        public StubGroupMembershipEvaluator(bool isMember)
        {
            _isMember = isMember;
        }

        public string DenialReason => NegotiateDenialReason;

        public bool IsMember(ClaimsPrincipal principal) => _isMember;
    }
}

public sealed class RequestAuditTestFixture : IAsyncLifetime
{
    internal RequestAuditTestHost DebugHost { get; private set; }

    internal RequestAuditTestHost WarningHost { get; private set; }

    public async Task InitializeAsync()
    {
        DebugHost = await RequestAuditTestHost.StartAsync(LogLevel.Debug);
        WarningHost = await RequestAuditTestHost.StartAsync(LogLevel.Warning);
    }

    public async Task DisposeAsync()
    {
        if (DebugHost != null)
        {
            await DebugHost.DisposeAsync();
        }

        if (WarningHost != null)
        {
            await WarningHost.DisposeAsync();
        }
    }
}

internal sealed class RequestAuditTestHost : IAsyncDisposable
{
    private const string TraceIdHeader = "X-Audit-Test-TraceId";
    private readonly WebApplication _app;
    private readonly HttpClient _client;
    private readonly SocketsHttpHandler _handler;
    private readonly ILogger _logger;
    private readonly CapturingAuditLogger _capturingLogger;
    private readonly DirectoryInfo _logDirectory;
    private bool _isStopped;

    private RequestAuditTestHost(
        WebApplication app,
        HttpClient client,
        SocketsHttpHandler handler,
        ILogger logger,
        CapturingAuditLogger capturingLogger,
        DirectoryInfo logDirectory)
    {
        _app = app;
        _client = client;
        _handler = handler;
        _logger = logger;
        _capturingLogger = capturingLogger;
        _logDirectory = logDirectory;
    }

    public static async Task<RequestAuditTestHost> StartAsync(
        LogLevel minimumLevel,
        bool useFileLogger = false,
        bool denyAuditRoute = false,
        bool registerSubjectResolver = true)
    {
        var logDirectory = Directory.CreateTempSubdirectory();
        var capturingLogger = useFileLogger ? null : new CapturingAuditLogger(minimumLevel);
        ILogger logger = useFileLogger
            ? new DataFrameworkLogger(
                EdgeSystemConstants.SystemLogSourceName,
                new LoggerConfiguration { LogLevel = minimumLevel },
                logDirectory.FullName + Path.DirectorySeparatorChar)
            : capturingLogger;
        var requestAuditLogger = logger as IRequestAuditLogger
            ?? throw new InvalidOperationException("The test logger must support request audit events.");
        try
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
            builder.Services.AddSingleton<ILogger>(logger);
            builder.Services.AddSingleton(requestAuditLogger);
            if (registerSubjectResolver)
            {
                builder.Services.AddSingleton<IRequestAuditSubjectResolver, TestSubjectResolver>();
            }

            var registry = new RuntimeAdministrationRegistry();
            registry.RegisterComponentCallbackFunction("adapter\r\n01", "test", () => Task.CompletedTask);
            builder.Services.AddSingleton<IRuntimeAdministrationRegistry>(registry);
            builder.Services.AddMvc(options =>
            {
                if (denyAuditRoute)
                {
                    options.Filters.Add(new DenyAuditRouteAuthorizationFilter());
                }
            }).AddApplicationPart(typeof(SystemAdministrationController).Assembly);

            var app = builder.Build();
            app.Use(async (context, next) =>
            {
                context.TraceIdentifier = context.Request.Headers[TraceIdHeader].ToString();
                await next();
            });
            app.UseRequestAuditMiddleware();
            app.UseRouting();

            app.Use(async (context, next) =>
            {
                switch (context.Request.Path.Value)
                {
                    case "/responses/success":
                        context.Response.StatusCode = StatusCodes.Status204NoContent;
                        return;
                    case "/responses/body":
                        await context.Response.WriteAsync("response-canary");
                        return;
                    case "/responses/unauthenticated":
                        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                        return;
                    case "/responses/denied":
                        context.Response.StatusCode = StatusCodes.Status403Forbidden;
                        return;
                    case "/responses/not-found":
                        context.Response.StatusCode = StatusCodes.Status404NotFound;
                        return;
                    case "/responses/error":
                        throw new InvalidOperationException("exception-canary");
                    case "/authentication/allowed":
                    case "/authentication/denied":
                    case "/authentication/challenge":
                    case "/authentication/unrecognized":
                    case "/authentication/resolver-failure":
                        SetAuthenticationResponse(context);
                        return;
                    default:
                        await next();
                        return;
                }
            });

            app.MapControllers();

            await app.StartAsync();
            var handler = new SocketsHttpHandler { UseProxy = false };
            var client = new HttpClient(handler, disposeHandler: false) { BaseAddress = new Uri(app.Urls.Single()) };
            return new RequestAuditTestHost(app, client, handler, logger, capturingLogger, logDirectory);
        }
        catch
        {
            (logger as IDisposable)?.Dispose();
            logDirectory.Delete(recursive: true);
            throw;
        }
    }

    public async Task<string> SendAsync(
        HttpMethod method,
        string path,
        HttpStatusCode expectedStatus,
        Action<HttpRequestMessage> configureRequest = null,
        string expectedResponseBody = null)
    {
        var traceId = Guid.NewGuid().ToString("N");
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Add(TraceIdHeader, traceId);
        configureRequest?.Invoke(request);

        using var response = await _client.SendAsync(request);
        Assert.Equal(expectedStatus, response.StatusCode);
        if (expectedResponseBody != null)
        {
            Assert.Equal(expectedResponseBody, await response.Content.ReadAsStringAsync());
        }

        return traceId;
    }

    public async Task<string> GetAuditRecordAsync(string traceId)
    {
        for (var attempt = 0; attempt < 50; attempt++)
        {
            var record = (await ReadLogLinesAsync())
                .SingleOrDefault(line =>
                    line.Contains("RequestAudit Subject=", StringComparison.Ordinal) &&
                    line.Contains(traceId, StringComparison.Ordinal));
            if (record != null)
            {
                return record;
            }

            await Task.Delay(20);
        }

        throw new InvalidOperationException($"No audit record was written for trace ID '{traceId}'.");
    }

    public async Task AssertNoAuditRecordAsync(string traceId)
    {
        await Task.Delay(100);
        var records = (await ReadLogLinesAsync())
            .Where(line =>
                line.Contains("RequestAudit Subject=", StringComparison.Ordinal) &&
                line.Contains(traceId, StringComparison.Ordinal))
            .ToArray();
        Assert.Empty(records);
    }

    public async Task<string[]> ReadLogLinesAsync()
    {
        if (_capturingLogger != null)
        {
            return _capturingLogger.GetMessages();
        }

        var files = _logDirectory.GetFiles("System-*.txt");
        var contents = await Task.WhenAll(files.Select(file => File.ReadAllLinesAsync(file.FullName)));
        return contents.SelectMany(lines => lines).ToArray();
    }

    public object GetLogField(string traceId, string fieldName)
    {
        return _capturingLogger.GetLogField(traceId, fieldName);
    }

    public async Task StopAsync()
    {
        if (_isStopped)
        {
            return;
        }

        await _app.StopAsync();
        (_logger as IDisposable)?.Dispose();
        _isStopped = true;
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        _handler.Dispose();
        await StopAsync();
        await _app.DisposeAsync();
        _logDirectory.Delete(recursive: true);
    }

    private static void SetAuthenticationResponse(HttpContext context)
    {
        var isUnrecognized = context.Request.Path == "/authentication/unrecognized";
        var resolverFails = context.Request.Path == "/authentication/resolver-failure";
        context.User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.Name, "claim-canary")],
            isUnrecognized ? "Other" : resolverFails ? TestSubjectResolver.FailureAuthenticationType : TestSubjectResolver.AuthenticationType));

        var feature = context.Features.Get<IRequestAuditFeature>();
        switch (context.Request.Path.Value)
        {
            case "/authentication/denied":
                feature.Reason = "not a member of local group 'Adapter Admins' (S-1-5-32-544)\r\nforged";
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                break;
            case "/authentication/challenge":
                feature.IsIntermediateChallenge = true;
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                break;
            default:
                context.Response.StatusCode = StatusCodes.Status204NoContent;
                break;
        }
    }

    private sealed class TestSubjectResolver : IRequestAuditSubjectResolver
    {
        public const string AuthenticationType = "Test";
        public const string FailureAuthenticationType = "ResolverFailure";

        public bool TryResolve(ClaimsPrincipal principal, out RequestAuditSubject subject)
        {
            if (principal.Identity?.AuthenticationType == FailureAuthenticationType)
            {
                throw new InvalidOperationException("resolver-exception-canary");
            }

            subject = principal.Identity?.AuthenticationType == AuthenticationType
                ? new RequestAuditSubject("DOMAIN\\user\r\n", "S-1-5-21-1", "Kerberos")
                : default;
            return principal.Identity?.AuthenticationType == AuthenticationType;
        }
    }

    private sealed class DenyAuditRouteAuthorizationFilter : IAuthorizationFilter
    {
        public void OnAuthorization(AuthorizationFilterContext context)
        {
            if (context.RouteData.Values.ContainsKey("componentId") || context.RouteData.Values.ContainsKey("facet"))
            {
                context.Result = new StatusCodeResult(StatusCodes.Status403Forbidden);
            }
        }
    }

    private sealed class CapturingAuditLogger : IRequestAuditLogger
    {
        private readonly ConcurrentQueue<(string Message, IReadOnlyList<KeyValuePair<string, object>> Properties)> _messages = new();
        private readonly LogLevel _minimumLevel;

        public CapturingAuditLogger(LogLevel minimumLevel)
        {
            _minimumLevel = minimumLevel;
        }

        public IDisposable BeginScope<TState>(TState state) => NullScope.Instance;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None && logLevel >= _minimumLevel;

        public void LogRequestAudit(LogLevel logLevel, RequestAuditEvent auditEvent)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            var properties = new List<KeyValuePair<string, object>>
            {
                new("Subject", auditEvent.Subject),
                new("SubjectSid", auditEvent.SubjectSid),
                new("Mechanism", auditEvent.Mechanism),
                new("RemoteIp", auditEvent.RemoteIp),
                new("Method", auditEvent.Method),
                new("RouteTemplate", auditEvent.RouteTemplate),
                new("ComponentId", auditEvent.ComponentId),
                new("StatusCode", auditEvent.StatusCode),
                new("Outcome", auditEvent.Outcome),
                new("DurationMs", auditEvent.DurationMs),
                new("TraceId", auditEvent.TraceId),
                new("Reason", auditEvent.Reason),
            };

            if (auditEvent.Facet != null)
            {
                properties.Add(new KeyValuePair<string, object>("Facet", auditEvent.Facet));
            }

            if (auditEvent.Function != null)
            {
                properties.Add(new KeyValuePair<string, object>("Function", auditEvent.Function));
            }

            if (auditEvent.Operation != null)
            {
                properties.Add(new KeyValuePair<string, object>("Operation", auditEvent.Operation));
            }

            _messages.Enqueue(($"[{logLevel}] RequestAudit {string.Join(" ", properties.Select(FormatProperty))}", properties));
        }

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception exception,
            Func<TState, Exception, string> formatter)
        {
            var message = formatter(state, exception);
            if (IsEnabled(logLevel))
            {
                _messages.Enqueue(($"[{logLevel}] {message}", state as IReadOnlyList<KeyValuePair<string, object>>));
            }
        }

        public string[] GetMessages() => _messages.Select(entry => entry.Message).ToArray();

        public object GetLogField(string traceId, string fieldName)
        {
            return _messages
                .Where(entry => entry.Message.Contains(traceId, StringComparison.Ordinal) && entry.Properties != null)
                .SelectMany(entry => entry.Properties)
                .Single(property => property.Key == fieldName).Value;
        }

        private static string FormatProperty(KeyValuePair<string, object> property)
        {
            var value = property.Key == "DurationMs"
                ? ((double)property.Value).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)
                : property.Value?.ToString() ?? "(null)";
            return $"{property.Key}={value}";
        }

        private sealed class NullScope : IDisposable
        {
            public static NullScope Instance { get; } = new();

            public void Dispose()
            {
            }
        }
    }
}
