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
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using AdapterFramework.Data.Framework.Host.Configuration;

namespace AdapterFramework.Data.Framework.Host.SystemMiddleware;

public sealed class RequestProtectionOptions
{
    public const string RequiredXRequestedWithHeaderName = "X-Requested-With";
    public const string RequiredXRequestedWithHeaderValue = "XMLHttpRequest";

    public IReadOnlyCollection<string> AllowedHosts { get; }

    public IReadOnlyCollection<string> AllowedOrigins { get; }

    private RequestProtectionOptions(IEnumerable<string> allowedHosts, IEnumerable<string> allowedOrigins)
    {
        AllowedHosts = allowedHosts.ToArray();
        AllowedOrigins = allowedOrigins.ToArray();
    }

    public static RequestProtectionOptions Create(IConfiguration configuration, IPAddress bindAddress, string clientFacingHostName,
        Func<IReadOnlyCollection<string>> resolveHostCandidates = null)
    {
        if (configuration is null)
        {
            throw new ArgumentNullException(nameof(configuration));
        }

        if (bindAddress is null)
        {
            throw new ArgumentNullException(nameof(bindAddress));
        }

        if (string.IsNullOrWhiteSpace(clientFacingHostName))
        {
            throw new ArgumentException("Value cannot be null or whitespace.", nameof(clientFacingHostName));
        }

        resolveHostCandidates ??= ResolveHostCandidates;

        var configuredAllowedHosts = ReadStringArraySetting(configuration, ConfigurationConstants.ApplicationRequestOriginValidationAllowedHostsKey);
        var configuredAllowedOrigins = ReadStringArraySetting(configuration, ConfigurationConstants.ApplicationCorsAllowedOriginsKey);

        var allowedHosts = configuredAllowedHosts?.Length > 0
            ? ValidateAllowedHosts(configuredAllowedHosts)
            : GetDefaultAllowedHosts(bindAddress, clientFacingHostName, resolveHostCandidates);

        var allowedOrigins = configuredAllowedOrigins?.Length > 0
            ? ValidateAllowedOrigins(configuredAllowedOrigins)
            : Array.Empty<string>();

        return new RequestProtectionOptions(allowedHosts, allowedOrigins);
    }

    private static IReadOnlyCollection<string> ValidateAllowedHosts(IEnumerable<string> values)
    {
        var normalized = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var value in values)
        {
            var candidate = value?.Trim();
            if (string.IsNullOrWhiteSpace(candidate))
            {
                throw new InvalidOperationException($"Invalid configuration entry in '{ConfigurationConstants.ApplicationRequestOriginValidationAllowedHostsKey}': '<empty>'.");
            }

            if (IPAddress.TryParse(candidate, out var ipAddress))
            {
                if (ipAddress.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
                {
                    throw new InvalidOperationException($"Invalid configuration entry in '{ConfigurationConstants.ApplicationRequestOriginValidationAllowedHostsKey}': '{candidate}'. Only IPv4 addresses are supported.");
                }

                normalized.Add(candidate);
                continue;
            }

            if (Uri.CheckHostName(candidate) == UriHostNameType.Unknown)
            {
                throw new InvalidOperationException($"Invalid configuration entry in '{ConfigurationConstants.ApplicationRequestOriginValidationAllowedHostsKey}': '{candidate}'.");
            }

            normalized.Add(candidate);
        }

        return normalized.ToArray();
    }

    private static IReadOnlyCollection<string> ValidateAllowedOrigins(IEnumerable<string> values)
    {
        var normalized = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var value in values)
        {
            var candidate = value?.Trim();
            if (string.IsNullOrWhiteSpace(candidate))
            {
                throw new InvalidOperationException($"Invalid configuration entry in '{ConfigurationConstants.ApplicationCorsAllowedOriginsKey}': '<empty>'.");
            }

            if (!TryParseAllowedOrigin(candidate, out var normalizedOrigin))
            {
                throw new InvalidOperationException($"Invalid configuration entry in '{ConfigurationConstants.ApplicationCorsAllowedOriginsKey}': '{candidate}'.");
            }

            normalized.Add(normalizedOrigin);
        }

        return normalized.ToArray();
    }

    private static bool TryParseAllowedOrigin(string origin, out string normalizedOrigin)
    {
        normalizedOrigin = null;

        if (!Uri.TryCreate(origin, UriKind.Absolute, out var originUri))
        {
            return false;
        }

        if (!string.Equals(originUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(originUri.Host)
            || !string.IsNullOrEmpty(originUri.Query)
            || !string.IsNullOrEmpty(originUri.Fragment)
            || !string.IsNullOrEmpty(originUri.UserInfo)
            || (originUri.AbsolutePath != "/" && !string.IsNullOrEmpty(originUri.AbsolutePath)))
        {
            return false;
        }

        normalizedOrigin = originUri.IsDefaultPort
            ? $"{Uri.UriSchemeHttps}://{originUri.Host}"
            : $"{Uri.UriSchemeHttps}://{originUri.Host}:{originUri.Port}";

        return true;
    }

    private static IEnumerable<string> GetDefaultAllowedHosts(IPAddress bindAddress, string clientFacingHostName,
        Func<IReadOnlyCollection<string>> resolveHostCandidates)
    {
        var defaultHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "localhost",
            "127.0.0.1",
        };

        if (IPAddress.IsLoopback(bindAddress))
        {
            defaultHosts.Add(clientFacingHostName);
            return defaultHosts;
        }

        foreach (var hostCandidate in resolveHostCandidates())
        {
            if (string.IsNullOrWhiteSpace(hostCandidate))
            {
                continue;
            }

            defaultHosts.Add(hostCandidate.Trim());
        }

        return defaultHosts;
    }

    private static IReadOnlyCollection<string> ResolveHostCandidates()
    {
        var hostEntry = Dns.GetHostEntry(Dns.GetHostName());
        var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(hostEntry.HostName))
        {
            candidates.Add(hostEntry.HostName);
        }

        foreach (var ipAddress in hostEntry.AddressList)
        {
            if (ipAddress.AddressFamily == AddressFamily.InterNetwork)
            {
                candidates.Add(ipAddress.ToString());
            }
        }

        return candidates.ToArray();
    }

    internal static bool TryNormalizeOrigin(string origin, out string normalizedOrigin)
    {
        return TryParseAllowedOrigin(origin, out normalizedOrigin);
    }

    private static string[] ReadStringArraySetting(IConfiguration configuration, string settingKey)
    {
        var stringSettingValue = configuration.GetValue<string>(settingKey);
        if (stringSettingValue is null)
        {
            return configuration.GetSection(settingKey).Get<string[]>();
        }

        try
        {
            var parsedValues = JsonSerializer.Deserialize<string[]>(stringSettingValue);
            if (parsedValues is null)
            {
                throw new InvalidOperationException($"Invalid configuration entry in '{settingKey}': '{stringSettingValue}'.");
            }

            return parsedValues;
        }
        catch (JsonException)
        {
            throw new InvalidOperationException($"Invalid configuration entry in '{settingKey}': '{stringSettingValue}'.");
        }
    }
}
