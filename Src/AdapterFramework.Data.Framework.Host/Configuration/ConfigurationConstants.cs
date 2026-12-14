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
namespace AdapterFramework.Data.Framework.Host.Configuration;

internal static class ConfigurationConstants
{
    internal const string ApplicationDataDirectoryKey = "ApplicationSettings:ApplicationDataDirectory";
    internal const string ApplicationPortKey = "ApplicationSettings:Https:Port";
    internal const string ApplicationBindAddressKey = "ApplicationSettings:BindAddress";
    internal const string ApplicationHttpsSettingsKey = "ApplicationSettings:Https";
    internal const string DeviceNameKey = "ApplicationSettings:DeviceName";
    internal const string MaxActiveAwaitableScopesKey = "ApplicationSettings:MaxActiveAwaitableScopes";
    internal const string AuthModeKey = "ApplicationSettings:Authentication:Mode";
    internal const string DefaultAuthorizationPolicy = "AccessAdapter";
    internal const string KerberosAuthorizationSectionKey = $"ApplicationSettings:Authorization:{DefaultAuthorizationPolicy}:Kerberos";
    internal const string KerberosLocalGroupNameKey = $"{KerberosAuthorizationSectionKey}:LocalGroup:Name";
    internal const string KerberosLocalGroupSidKey = $"{KerberosAuthorizationSectionKey}:LocalGroup:Sid";
    internal const string LoopbackBindAddr = "127.0.0.1";
    internal const string DefaultAppSettingsFileName = "appsettings.json";
    internal const string AppSettingsFileTemplate = "appsettings.{0}.json";
    internal const string DefaultInstanceId = "1";
    internal const string ApplicationDataDirectoryParameter = "--applicationdatadirectory:";
    internal const string ApplicationPortParameter = "--port:";
    internal const string DeviceNameParameter = "--devicename:";
    internal const string InstanceParameter = "--instance:";
    internal const string KerberosLocalGroupParameter = "--kerberoslocalgroup:";
    internal const string KerberosLocalGroupSidParameter = "--kerberoslocalgroupsid:";

    internal const string BaseUri = "https://{0}:{1}";

    internal const int MinPortNumber = 1024;
    internal const int MaxPortNumber = 49151;

    internal enum AuthModeEnum
    {
        Kerberos,
        Bearer,
        None
    }
}
