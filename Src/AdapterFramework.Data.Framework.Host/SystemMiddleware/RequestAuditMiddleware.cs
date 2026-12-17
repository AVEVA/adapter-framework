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
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Filters;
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
    private static readonly (string Key, string Template)[] AdditionalRouteFields =
    [
        ("facet", " Facet={Facet}"),
        ("function", " Function={Function}"),
        ("operation", " Operation={Operation}"),
    ];
    private const string AnonymousSubject = "anonymous";
    private const string UnknownSubject = "unknown";
    private readonly RequestDelegate _next;
    private readonly ILogger _systemLogger;
    private readonly IRequestAuditSubjectResolver[] _subjectResolvers;

    /// <summary>
    /// Initializes a new instance of the <see cref="RequestAuditMiddleware"/> class.
    /// </summary>
    /// <param name="next">The next handler in the request pipeline.</param>
    /// <param name="systemLogger">The adapter System logger.</param>
    /// <param name="subjectResolvers">The caller identity resolvers registered by the enabled authentication modes.</param>
    public RequestAuditMiddleware(RequestDelegate next, ILogger systemLogger, IEnumerable<IRequestAuditSubjectResolver> subjectResolvers)
    {
        _next = next;
        _systemLogger = systemLogger;
        _subjectResolvers = subjectResolvers.ToArray();
    }

    /// <summary>
    /// Registers an audit entry to be written when a mutating request completes.
    /// </summary>
    /// <param name="context">The HTTP request context.</param>
    /// <returns>The task for the remainder of the pipeline.</returns>
    public Task InvokeAsync(HttpContext context)
    {
        var method = context.Request.Method;
        if (!HttpMethods.IsPost(method) && !HttpMethods.IsPut(method) &&
            !HttpMethods.IsPatch(method) && !HttpMethods.IsDelete(method))
        {
            return _next(context);
        }

        var started = Stopwatch.GetTimestamp();
        var remoteIp = context.Connection.RemoteIpAddress?.ToString();
        var traceId = context.TraceIdentifier.ReplaceLineEndings(string.Empty);
        var mvcRoute = new MvcRoute();
        context.Features.Set(mvcRoute);
        var auditFeature = new RequestAuditFeature();
        context.Features.Set<IRequestAuditFeature>(auditFeature);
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

            var subject = ResolveSubject(context.User, traceId);

            var endpoint = context.GetEndpoint() as RouteEndpoint;
            var routeTemplate = (endpoint?.RoutePattern.RawText ?? mvcRoute.Template)?.ReplaceLineEndings(string.Empty);
            var routeValues = endpoint == null ? mvcRoute.Values : context.Request.RouteValues;
            var componentId = routeValues[ComponentIdRouteKey] as string;
            componentId = componentId?.ReplaceLineEndings(string.Empty);
            var durationMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;

            LogAudit(_systemLogger, level, Sanitize(subject.Name), Sanitize(subject.Sid), Sanitize(subject.Mechanism),
                remoteIp, method, routeTemplate, componentId, status, outcome, durationMs, traceId, Sanitize(reason), routeValues);

            return Task.CompletedTask;
        });

        return _next(context);
    }

    private RequestAuditSubject ResolveSubject(ClaimsPrincipal principal, string traceId)
    {
        if (principal?.Identity?.IsAuthenticated != true)
        {
            return new RequestAuditSubject(AnonymousSubject, null, null);
        }

        foreach (var resolver in _subjectResolvers)
        {
            try
            {
                if (resolver.TryResolve(principal, out var subject))
                {
                    return subject;
                }
            }
            catch (Exception)
            {
                LogSubjectResolverFailure(_systemLogger, resolver.GetType().Name, traceId);
            }
        }

        // Never fall back to arbitrary principal claims; an unrecognized principal is recorded without identity details.
        return new RequestAuditSubject(UnknownSubject, null, null);
    }

    private static string Sanitize(string value) => value?.ReplaceLineEndings(string.Empty);

    [SuppressMessage("Usage", "CA2254:Template should be a static expression",
        Justification = "The template is assembled only from constant audit field names.")]
    private static void LogAudit(ILogger logger, LogLevel level, string subject, string subjectSid,
        string mechanism, string remoteIp, string method, string routeTemplate, string componentId,
        int statusCode, string outcome, double durationMs, string traceId, string reason, RouteValueDictionary routeValues)
    {
        var template = "RequestAudit Subject={Subject} SubjectSid={SubjectSid} Mechanism={Mechanism} RemoteIp={RemoteIp} " +
                       "Method={Method} RouteTemplate={RouteTemplate} ComponentId={ComponentId} StatusCode={StatusCode} " +
                       "Outcome={Outcome} DurationMs={DurationMs:0.###} TraceId={TraceId} Reason={Reason}";
        var values = new List<object>
        {
            subject, subjectSid, mechanism, remoteIp, method, routeTemplate, componentId,
            statusCode, outcome, durationMs, traceId, reason,
        };

        foreach (var (key, fieldTemplate) in AdditionalRouteFields)
        {
            if (routeValues[key] is string value)
            {
                template += fieldTemplate;
                values.Add(Sanitize(value));
            }
        }

        logger.Log(level, new EventId(0, DataFrameworkLogger.RequestAuditEventName), template, values.ToArray());
    }

    [LoggerMessage(EventName = "RequestAuditSubjectResolverFailure", Level = LogLevel.Warning,
        Message = "Request audit subject resolver {ResolverType} failed for trace {TraceId}; continuing with other resolvers.")]
    private static partial void LogSubjectResolverFailure(ILogger logger, string resolverType, string traceId);

    // Legacy MVC does not expose a RouteEndpoint. Capture only the matched template and allowed route values.
    internal sealed class RouteCaptureFilter : IAuthorizationFilter, IOrderedFilter
    {
        /// <inheritdoc />
        public int Order => int.MinValue;

        /// <inheritdoc />
        public void OnAuthorization(AuthorizationFilterContext context)
        {
            var route = context.HttpContext.Features.Get<MvcRoute>();
            if (route != null)
            {
                route.Template = context.ActionDescriptor.AttributeRouteInfo?.Template;
                route.Values[ComponentIdRouteKey] = context.RouteData.Values[ComponentIdRouteKey];
                foreach (var (key, _) in AdditionalRouteFields)
                {
                    if (context.RouteData.Values.TryGetValue(key, out var value))
                    {
                        route.Values[key] = value;
                    }
                }
            }
        }
    }

    private sealed class MvcRoute
    {
        public string Template { get; set; }

        public RouteValueDictionary Values { get; } = new();
    }
}
