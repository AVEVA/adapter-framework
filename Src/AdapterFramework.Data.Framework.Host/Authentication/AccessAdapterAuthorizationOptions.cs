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

namespace AdapterFramework.Data.Framework.Host.Authentication;

internal sealed class AccessAdapterAuthorizationOptions
{
    public const string SectionName =
        "ApplicationSettings:Authorization:AccessAdapter";

    public const string KerberosSectionName =
        $"{SectionName}:Kerberos";

    public KerberosAuthorizationOptions Kerberos { get; set; }
        = new();

    public BearerAuthorizationOptions Bearer { get; set; }
        = new();
}

internal sealed class KerberosAuthorizationOptions
{
    public WindowsLocalGroupOptions LocalGroup { get; set; }
        = new();

    public DirectoryGroupOptions DirectoryGroup { get; set; }
        = new();
}

internal sealed class BearerAuthorizationOptions
{
    public string CallerClaim { get; set; } = string.Empty;

    public IList<string> AllowedValues { get; set; } = new List<string>();

    public string RequiredScope { get; set; } = string.Empty;
}

internal sealed class DirectoryGroupOptions
{
    public string Name { get; set; } = string.Empty;
}

internal sealed class WindowsLocalGroupOptions
{
    public string Name { get; set; } = string.Empty;

    public string Sid { get; set; } = string.Empty;
}
