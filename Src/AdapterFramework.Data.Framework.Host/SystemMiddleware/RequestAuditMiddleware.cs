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
#nullable enable

using System;
using System.Diagnostics;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;
using AdapterFramework.Data.Framework.Logger;

namespace AdapterFramework.Data.Framework.Host.SystemMiddleware;

/// <summary>
/// Writes one audit record to the System log for each POST, PUT, PATCH or DELETE request on the listener.
/// </summary>
/// <remarks>
/// GET, HEAD and OPTIONS requests are not audited. Unauthenticated callers are recorded as anonymous.
/// Authentication modes extend the record by registering an <see cref="IRequestAuditSubjectResolver"/>
/// and by setting <see cref="IRequestAuditFeature"/> on the request.
/// </remarks>
internal sealed partial class RequestAuditMiddleware
{
    private const string ComponentIdRouteKey = "componentId";
    private const string AnonymousSubject = "anonymous";
    private const string UnknownSubject = "unknown";
    private readonly RequestDelegate _next;
    private readonly IRequestAuditLogger _systemLogger;
    private readonly IRequestAuditSubjectResolver? _subjectResolver;

    /// <summary>
    /// Initializes a new instance of the <see cref="RequestAuditMiddleware"/> class.
    /// </summary>
    /// <param name="next">The next handler in the request pipeline.</param>
    /// <param name="systemLogger">The adapter System logger.</param>
    /// <param name="subjectResolver">The caller identity resolver registered by the active authentication mode, if any.</param>
    public RequestAuditMiddleware(RequestDelegate next, IRequestAuditLogger systemLogger, IRequestAuditSubjectResolver? subjectResolver = null)
    {
        _next = next;
        _systemLogger = systemLogger;
        _subjectResolver = subjectResolver;
    }

    /// <summary>
    /// Registers an audit entry to be written when a mutating request completes.
    /// </summary>
    /// <param name="context">The HTTP request context.</param>
    /// <returns>The task for the remainder of the pipeline.</returns>
    public async Task InvokeAsync(HttpContext context)
    {
        var method = context.Request.Method;
        if (!HttpMethods.IsPost(method) && !HttpMethods.IsPut(method) &&
            !HttpMethods.IsPatch(method) && !HttpMethods.IsDelete(method))
        {
            await _next(context);
            return;
        }

        var started = Stopwatch.GetTimestamp();
        var remoteIp = context.Connection.RemoteIpAddress?.ToString();
        var traceId = context.TraceIdentifier.ReplaceLineEndings(string.Empty);
        var auditFeature = new RequestAuditFeature();
        context.Features.Set<IRequestAuditFeature>(auditFeature);
        RequestAuditSubject? capturedSubject = null;
        context.Response.OnCompleted(() =>
        {
            var status = context.Response.StatusCode;
            if (status == StatusCodes.Status401Unauthorized && auditFeature.IsIntermediateChallenge)
            {
                return Task.CompletedTask;
            }

            var (level, outcome, reason) = status switch
            {
                >= 200 and < 300 => (LogLevel.Information, "Succeeded", null),
                StatusCodes.Status401Unauthorized => (LogLevel.Warning, "Unauthenticated", auditFeature.Reason ?? "Authentication required or failed"),
                StatusCodes.Status403Forbidden => (LogLevel.Warning, "Denied", auditFeature.Reason ?? "Request forbidden"),
                _ => (LogLevel.Information, "Failed", auditFeature.Reason),
            };

            if (!_systemLogger.IsEnabled(level))
            {
                return Task.CompletedTask;
            }

            var subject = capturedSubject ?? ResolveSubject(context.User, traceId);

            var endpoint = context.GetEndpoint() as RouteEndpoint;
            var routeTemplate = endpoint?.RoutePattern.RawText?.ReplaceLineEndings(string.Empty);
            var routeValues = context.Request.RouteValues;
            var componentId = routeValues[ComponentIdRouteKey] as string;
            componentId = componentId?.ReplaceLineEndings(string.Empty);
            var durationMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;

            _systemLogger.LogRequestAudit(level, new RequestAuditEvent
            {
                Subject = Sanitize(subject.Name) ?? UnknownSubject,
                SubjectSid = Sanitize(subject.Sid),
                Mechanism = Sanitize(subject.Mechanism),
                RemoteIp = remoteIp,
                Method = method,
                RouteTemplate = routeTemplate,
                ComponentId = componentId,
                StatusCode = status,
                Outcome = outcome,
                DurationMs = durationMs,
                TraceId = traceId,
                Reason = Sanitize(reason),
                Facet = Sanitize(routeValues["facet"] as string),
                Function = Sanitize(routeValues["function"] as string),
                Operation = Sanitize(routeValues["operation"] as string),
            });

            return Task.CompletedTask;
        });

        try
        {
            await _next(context);
        }
        finally
        {
            // Authentication handlers such as Negotiate dispose the caller identity when the response completes,
            // so resolve it while the pipeline still owns it.
            capturedSubject = ResolveSubject(context.User, traceId);
            if (context.Response.StatusCode == StatusCodes.Status401Unauthorized &&
                _subjectResolver?.IsIntermediateChallenge(context) == true)
            {
                auditFeature.IsIntermediateChallenge = true;
            }
        }
    }

    private RequestAuditSubject ResolveSubject(ClaimsPrincipal principal, string traceId)
    {
        if (principal?.Identity?.IsAuthenticated != true)
        {
            return new RequestAuditSubject(AnonymousSubject, null, null);
        }

        if (_subjectResolver != null)
        {
            try
            {
                if (_subjectResolver.TryResolve(principal, out var subject))
                {
                    return subject;
                }
            }
            catch (Exception exception)
            {
                LogSubjectResolverFailure(_systemLogger, _subjectResolver.GetType().Name, exception.GetType().Name, traceId);
            }
        }

        // Never fall back to arbitrary principal claims; an unrecognized principal is recorded without identity details.
        return new RequestAuditSubject(UnknownSubject, null, null);
    }

    private static string? Sanitize(string? value) => value?.ReplaceLineEndings(string.Empty);

    [LoggerMessage(EventName = "RequestAuditSubjectResolverFailure", Level = LogLevel.Warning,
        Message = "Request audit subject resolver {ResolverType} failed with {FailureType} for trace {TraceId}; recording unknown subject.")]
    private static partial void LogSubjectResolverFailure(ILogger logger, string resolverType, string failureType, string traceId);
}
