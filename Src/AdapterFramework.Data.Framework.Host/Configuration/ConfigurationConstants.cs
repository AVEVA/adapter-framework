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
    internal const string ApplicationHstsSettingsKey = "ApplicationSettings:Https:Hsts";
    internal const string ApplicationSecurityHeadersContentSecurityPolicyKey = "ApplicationSettings:SecurityHeaders:ContentSecurityPolicy";
    internal const string ApplicationCorsAllowedOriginsKey = "ApplicationSettings:Cors:AllowedOrigins";
    internal const string ApplicationRequestOriginValidationAllowedHostsKey = "ApplicationSettings:RequestOriginValidation:AllowedHosts";
    internal const string HstsMaxAgeDaysKey = "ApplicationSettings:Https:Hsts:MaxAgeDays";
    internal const string DeviceNameKey = "ApplicationSettings:DeviceName";
    internal const string MaxActiveAwaitableScopesKey = "ApplicationSettings:MaxActiveAwaitableScopes";
    internal const string HttpsServerCertificateSection = "ApplicationSettings:Https:ServerCertificate";
    internal const string HttpsServerCertificateSelectionModeKey = "ApplicationSettings:Https:ServerCertificate:SelectionMode";
    internal const string HttpsServerCertificateThumbprintKey = "ApplicationSettings:Https:ServerCertificate:Thumbprint";
    internal const string HttpsServerCertificatePathKey = "ApplicationSettings:Https:ServerCertificate:Path";
    internal const string HttpsServerCertificateKeyPathKey = "ApplicationSettings:Https:ServerCertificate:KeyPath";
    internal const string HttpsServerCertificateStoreNameKey = "ApplicationSettings:Https:ServerCertificate:StoreName";
    internal const string HttpsServerCertificateStoreLocationKey = "ApplicationSettings:Https:ServerCertificate:StoreLocation";
    internal const string HttpsServerCertificateValidationModeKey = "ApplicationSettings:Https:ServerCertificate:ValidationMode";
    internal const string DefaultAppSettingsFileName = "appsettings.json";
    internal const string AppSettingsFileTemplate = "appsettings.{0}.json";
    internal const string DefaultInstanceId = "1";
    internal const string ApplicationDataDirectoryParameter = "--applicationdatadirectory:";
    internal const string ApplicationPortParameter = "--port:";
    internal const string ApplicationBindAddressParameter = "--bindaddress:";
    internal const string CorsAllowedOriginsParameter = "--corsallowedorigins:";
    internal const string SecurityContentSecurityPolicyParameter = "--securitycsp:";
    internal const string ApiAllowedHostsParameter = "--apiallowedhosts:";
    internal const string DeviceNameParameter = "--devicename:";
    internal const string InstanceParameter = "--instance:";

    internal const string BaseUri = "https://{0}:{1}";
    internal const string DefaultBindAddress = "127.0.0.1";

    internal const int MinPortNumber = 1024;
    internal const int MaxPortNumber = 49151;

    // Matches the installer's HTTPS_HSTS_MAX_AGE_DAYS limit (about 100 years); TimeSpan.FromDays overflows above 10,675,199.
    internal const int MaxHstsMaxAgeDays = 36500;
}
