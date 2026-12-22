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
using System.Net.Sockets;
using Microsoft.Extensions.Configuration;

namespace AdapterFramework.Data.Framework.Host.SystemMiddleware;

public sealed class RequestProtectionOptions
{
    public const string DefaultContentSecurityPolicy = "default-src 'self';object-src 'none';frame-ancestors 'none'";
    public const string RequiredXRequestedWithHeaderName = "X-Requested-With";
    public const string RequiredXRequestedWithHeaderValue = "XMLHttpRequest";

    public IReadOnlyCollection<string> AllowedHosts { get; }

    public IReadOnlyCollection<string> AllowedOrigins { get; }

    public string ContentSecurityPolicy { get; }

    private RequestProtectionOptions(IEnumerable<string> allowedHosts, IEnumerable<string> allowedOrigins, string contentSecurityPolicy)
    {
        AllowedHosts = Normalize(allowedHosts);
        AllowedOrigins = Normalize(allowedOrigins);
        ContentSecurityPolicy = string.IsNullOrWhiteSpace(contentSecurityPolicy) ? DefaultContentSecurityPolicy : contentSecurityPolicy.Trim();
    }

    public static RequestProtectionOptions Create(IConfiguration configuration, string bindAddress)
    {
        if (configuration is null)
        {
            throw new ArgumentNullException(nameof(configuration));
        }

        var configuredAllowedHosts = configuration.GetSection("RequestOriginValidation:AllowedHosts").Get<string[]>();
        var configuredAllowedOrigins = configuration.GetSection("Cors:AllowedOrigins").Get<string[]>();
        var contentSecurityPolicy = configuration.GetValue<string>("SecurityHeaders:ContentSecurityPolicy");

        var allowedHosts = configuredAllowedHosts?.Length > 0
            ? configuredAllowedHosts
            : GetDefaultAllowedHosts(bindAddress);

        return new RequestProtectionOptions(allowedHosts, configuredAllowedOrigins ?? Array.Empty<string>(), contentSecurityPolicy);
    }

    private static IReadOnlyCollection<string> Normalize(IEnumerable<string> values)
    {
        return values
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static IEnumerable<string> GetDefaultAllowedHosts(string bindAddress)
    {
        var defaultHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "localhost",
            "127.0.0.1",
        };

        if (!string.Equals(bindAddress, "0.0.0.0", StringComparison.Ordinal))
        {
            return defaultHosts;
        }

        try
        {
            var hostEntry = Dns.GetHostEntry(Dns.GetHostName());
            if (!string.IsNullOrWhiteSpace(hostEntry.HostName))
            {
                defaultHosts.Add(hostEntry.HostName);
            }

            foreach (var ipAddress in hostEntry.AddressList)
            {
                if (ipAddress.AddressFamily == AddressFamily.InterNetwork)
                {
                    defaultHosts.Add(ipAddress.ToString());
                }
            }
        }
        catch (SocketException)
        {
        }

        return defaultHosts;
    }
}
