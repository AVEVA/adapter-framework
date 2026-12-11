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

namespace AdapterFramework.Data.Framework.Host.Helpers;

internal static class HostNameResolver
{
    public static HostNameSet Resolve()
    {
        string shortName = null;
        string fqdn = null;
        
        try
        {
            shortName = Dns.GetHostName();
        }
        catch (SocketException e)
        {
            throw new InvalidOperationException("Unable to resolve the local machine's host name.", e);
        }

        try
        {   
            fqdn = Dns.GetHostEntry(shortName).HostName.TrimEnd('.');
        }
        catch (Exception e) when (e is SocketException or ArgumentException)
        {
            fqdn = null;
        }
        
        return new HostNameSet(shortName, fqdn);    
    }
}
