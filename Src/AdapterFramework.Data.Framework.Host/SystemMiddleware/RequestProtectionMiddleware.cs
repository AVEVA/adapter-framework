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
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;
using AdapterFramework.Data.Framework.Abstractions.Web;
using AdapterFramework.Data.Framework.Extensions;

namespace AdapterFramework.Data.Framework.Host.SystemMiddleware;

public sealed class RequestProtectionMiddleware
{
    private const string AccessControlRequestMethodHeader = "Access-Control-Request-Method";
    private const string OriginHeader = "Origin";

    private static readonly PathString _configurationRoutePrefix =
        new($"/{RouteConstants.BaseConfigurationRoute.TrimEnd('/')}");

    private readonly RequestDelegate _next;
    private readonly RequestProtectionOptions _requestProtectionOptions;

    public RequestProtectionMiddleware(RequestDelegate next, RequestProtectionOptions requestProtectionOptions)
    {
        _next = next;
        _requestProtectionOptions = requestProtectionOptions;
    }

    public async Task Invoke(HttpContext context)
    {
        ThrowHelper.ThrowIfArgumentNull(context, nameof(context));

        if (!context.Request.Path.StartsWithSegments(_configurationRoutePrefix, StringComparison.OrdinalIgnoreCase))
        {
            await _next(context);
            return;
        }

        if (!IsAllowedHost(context.Request.Host.Host))
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        if (IsCorsPreflightRequest(context.Request))
        {
            await _next(context);
            return;
        }

        if (!HasRequiredCustomHeader(context.Request.Headers))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        if (!IsAllowedOrigin(context.Request.Headers, context.Request.Scheme, context.Request.Host.Host, context.Request.Host.Port))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        await _next(context);
    }

    private bool IsAllowedHost(string host)
    {
        return !string.IsNullOrWhiteSpace(host)
            && _requestProtectionOptions.AllowedHosts.Contains(host, StringComparer.OrdinalIgnoreCase);
    }

    private static bool HasRequiredCustomHeader(IHeaderDictionary requestHeaders)
    {
        if (!requestHeaders.TryGetValue(RequestProtectionOptions.RequiredXRequestedWithHeaderName, out var headerValues))
        {
            return false;
        }

        return headerValues.Count == 1
            && string.Equals(headerValues[0], RequestProtectionOptions.RequiredXRequestedWithHeaderValue, StringComparison.Ordinal);
    }

    private bool IsAllowedOrigin(IHeaderDictionary requestHeaders, string requestScheme, string requestHost, int? requestPort)
    {
        if (!requestHeaders.TryGetValue(OriginHeader, out StringValues originValues))
        {
            return true;
        }

        if (originValues.Count != 1)
        {
            return false;
        }

        var origin = originValues[0];
        if (string.IsNullOrWhiteSpace(origin) || string.Equals(origin, "null", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (origin.EndsWith('/'))
        {
            return false;
        }

        if (!RequestProtectionOptions.TryNormalizeOrigin(origin, out var normalizedOrigin))
        {
            return false;
        }

        var originUri = new Uri(normalizedOrigin, UriKind.Absolute);

        if (IsSameValidatedApiOrigin(originUri, requestScheme, requestHost, requestPort))
        {
            return true;
        }

        return _requestProtectionOptions.AllowedOrigins.Contains(normalizedOrigin, StringComparer.OrdinalIgnoreCase);
    }

    private bool IsSameValidatedApiOrigin(Uri originUri, string requestScheme, string requestHost, int? requestPort)
    {
        if (string.IsNullOrWhiteSpace(requestHost) || !IsAllowedHost(requestHost))
        {
            return false;
        }

        if (!string.Equals(originUri.Scheme, requestScheme, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.Equals(originUri.Host, requestHost, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (requestPort is null)
        {
            return originUri.IsDefaultPort;
        }

        return originUri.Port == requestPort;
    }

    private static bool IsCorsPreflightRequest(HttpRequest request)
    {
        return HttpMethods.IsOptions(request.Method)
            && request.Headers.ContainsKey(OriginHeader)
            && request.Headers.ContainsKey(AccessControlRequestMethodHeader);
    }
}
