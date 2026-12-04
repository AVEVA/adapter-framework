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
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;

namespace AdapterFramework.Data.Framework.Host;

internal static class HostHelper
{
    internal static bool TryResolveHostNameWindows(ILogger _systemLogger, out string hostName)
    {
        hostName = string.Empty;
        string shortHostName;
        try
        {
            shortHostName = Environment.MachineName;
        }
        catch (InvalidOperationException)
        {
            shortHostName = string.Empty;
        }

        try
        {
            string fullyQualifiedHostName = Dns.GetHostEntry(shortHostName).HostName.TrimEnd('.');
            if (fullyQualifiedHostName.Contains('.') &&
                IsValidHostName(fullyQualifiedHostName))
            {
                hostName = fullyQualifiedHostName;
                return true;
            }
        }
        catch (Exception exception)
        when (exception is SocketException || exception is ArgumentException)
        {
            if (!IsValidHostName(shortHostName))
            {
                _systemLogger?.LogWarning(
                    "Unable to determine a valid machine host or domain name. The client URL and expected HTTP SPN could not be logged.");
            }
            else
            {
                _systemLogger?.LogWarning(
                    exception,
                    "Unable to resolve the fully qualified host name for {ShortHostName}; using the short machine name.",
                    shortHostName);
            }
        }

        hostName = shortHostName;
        return true;
    }

    internal static bool IsValidHostName(string hostName)
    {
        return !string.IsNullOrWhiteSpace(hostName) &&
            Uri.CheckHostName(hostName) == UriHostNameType.Dns;
    }

    internal static bool IsLoopback(string bindAddr)
    {
        return IPAddress.TryParse(bindAddr, out var address) && IPAddress.IsLoopback(address);
    }
}
