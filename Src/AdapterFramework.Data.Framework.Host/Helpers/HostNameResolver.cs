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

namespace AdapterFramework.Data.Framework.Host.Helpers;

internal static class HostNameResolver
{
    public static HostNameSet Resolve(ILogger _systemLogger)
    {
        const string UnableToResolveMachineNameAndFqdn = "Unable to determine a valid machine host or domain name. The client URL could not be logged; Kerberos SPN-dependent authentication (if enabled) may also be affected.";        
        string shortName = null;
        string fqdn = null;

        try
        {
            shortName = Environment.MachineName;
        }
        catch (InvalidOperationException)
        {
            shortName = string.Empty;
        }

        try
        {
            var dnsName = Dns.GetHostEntry(shortName).HostName.TrimEnd('.');

            if (dnsName.Contains('.') && IsValidHostName(dnsName)) 
            { 
                fqdn = dnsName;
            }
            else if (string.IsNullOrEmpty(shortName))
            {
                _systemLogger.LogWarning(UnableToResolveMachineNameAndFqdn);
            }
        }
        catch (Exception e) when (e is SocketException or ArgumentException)
        {
            if (string.IsNullOrEmpty(shortName) || !IsValidHostName(shortName))
            {
                _systemLogger.LogWarning(UnableToResolveMachineNameAndFqdn);
            }
        }

        return new HostNameSet(shortName, fqdn);
    }

    internal static bool IsValidHostName(string hostName)
    {
        return !string.IsNullOrWhiteSpace(hostName) &&
            Uri.CheckHostName(hostName) == UriHostNameType.Dns;
    }

    internal static bool IsLoopback(IPAddress bindAddr)
    {
        return IPAddress.IsLoopback(bindAddr);
    }
}

