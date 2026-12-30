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
using System.Globalization;
using System.Linq;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using AdapterFramework.Data.Framework.Host.Helpers;

namespace AdapterFramework.Data.Framework.Host.Configuration;

internal class StartupArgumentsParser
{
    private static readonly (string Parameter, string Key, bool IsJsonArray)[] RequestProtectionArguments =
    {
        (ConfigurationConstants.ApplicationBindAddressParameter, ConfigurationConstants.ApplicationBindAddressKey, false),
        (ConfigurationConstants.CorsAllowedOriginsParameter, ConfigurationConstants.ApplicationCorsAllowedOriginsKey, true),
        (ConfigurationConstants.SecurityContentSecurityPolicyParameter, ConfigurationConstants.ApplicationSecurityHeadersContentSecurityPolicyKey, false),
        (ConfigurationConstants.ApiAllowedHostsParameter, ConfigurationConstants.ApplicationRequestOriginValidationAllowedHostsKey, true),
    };

    public static bool Parse(string[] arguments, Dictionary<string, string> configurationValueOverride, out string errorMessage, out string warningMessage, out bool commandLineOverridesSelectionMode)
    {
        errorMessage = null;
        warningMessage = null;
        commandLineOverridesSelectionMode = false;
        bool certPathsSet = false;

        if (!arguments.Any(arg => arg.StartsWith(ConfigurationConstants.ServerCertificateThumbprintParameter, StringComparison.InvariantCultureIgnoreCase))
             && (arguments.Any(arg => arg.StartsWith(ConfigurationConstants.ServerCertificateStoreLocationParameter, StringComparison.InvariantCultureIgnoreCase))
                || arguments.Any(arg => arg.StartsWith(ConfigurationConstants.ServerCertificateStoreNameParameter, StringComparison.InvariantCultureIgnoreCase))))
        {
            warningMessage = $"There is no {ConfigurationConstants.ServerCertificateThumbprintParameter.TrimEnd(':')} argument provided. Arguments {ConfigurationConstants.ServerCertificateStoreLocationParameter.TrimEnd(':')}, {ConfigurationConstants.ServerCertificateStoreNameParameter.TrimEnd(':')} will be ignored.";
        }

        foreach (var argument in arguments)
        {
            if (argument.Equals(ConfigurationConstants.AuthModeParameter.TrimEnd(':'), StringComparison.OrdinalIgnoreCase) ||
                argument.StartsWith(ConfigurationConstants.AuthModeParameter, StringComparison.OrdinalIgnoreCase))
            {
                var mode = argument.Length >= ConfigurationConstants.AuthModeParameter.Length
                    ? argument[ConfigurationConstants.AuthModeParameter.Length..].Trim()
                    : string.Empty;
                if (mode.Equals(nameof(ConfigurationConstants.AuthModeEnum.Kerberos), StringComparison.OrdinalIgnoreCase))
                {
                    configurationValueOverride[ConfigurationConstants.AuthModeKey] = nameof(ConfigurationConstants.AuthModeEnum.Kerberos);
                }
                else if (mode.Equals(nameof(ConfigurationConstants.AuthModeEnum.None), StringComparison.OrdinalIgnoreCase))
                {
                    configurationValueOverride[ConfigurationConstants.AuthModeKey] = nameof(ConfigurationConstants.AuthModeEnum.None);
                }
                else
                {
                    errorMessage = "Startup argument --authmode requires Kerberos or None. Bearer is not supported.";
                    return false;
                }

                continue;
            }

            foreach (var (parameter, key, isJsonArray) in RequestProtectionArguments)
            {
                if (argument.Equals(parameter.TrimEnd(':'), StringComparison.OrdinalIgnoreCase))
                {
                    errorMessage = $"Invalid input provided for startup argument {argument}. Expected {parameter}<value>.";
                    return false;
                }

                if (!argument.StartsWith(parameter, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!TryGetStringArgumentValue(argument, parameter, out var value, out errorMessage))
                {
                    return false;
                }

                if (isJsonArray && !IsJsonStringArray(value))
                {
                    errorMessage = $"Invalid input provided for startup argument {parameter}. Expected a JSON array of strings.";
                    return false;
                }

                configurationValueOverride[key] = value;
                break;
            }

            if (argument.Equals(ConfigurationConstants.KerberosLocalGroupParameter.TrimEnd(':'), StringComparison.OrdinalIgnoreCase) ||
                argument.Equals(ConfigurationConstants.KerberosLocalGroupSidParameter.TrimEnd(':'), StringComparison.OrdinalIgnoreCase))
            {
                errorMessage = $"Invalid input provided for startup argument {argument}. Expected {argument}:<value>.";
                return false;
            }

            var kerberosParameter = argument.StartsWith(ConfigurationConstants.KerberosLocalGroupParameter, StringComparison.InvariantCultureIgnoreCase)
                ? ConfigurationConstants.KerberosLocalGroupParameter
                : argument.StartsWith(ConfigurationConstants.KerberosLocalGroupSidParameter, StringComparison.InvariantCultureIgnoreCase)
                    ? ConfigurationConstants.KerberosLocalGroupSidParameter
                    : null;
            if (kerberosParameter != null)
            {
                if (!TryGetStringArgumentValue(argument, kerberosParameter, out var groupValue, out errorMessage))
                {
                    return false;
                }

                var configurationKey = kerberosParameter == ConfigurationConstants.KerberosLocalGroupParameter
                    ? ConfigurationConstants.KerberosLocalGroupNameKey
                    : ConfigurationConstants.KerberosLocalGroupSidKey;
                configurationValueOverride[configurationKey] = groupValue;
            }

            if (argument.StartsWith(ConfigurationConstants.ApplicationPortParameter, StringComparison.InvariantCultureIgnoreCase))
            {
                var applicationPortString = argument[ConfigurationConstants.ApplicationPortParameter.Length..].Trim();
                if (!int.TryParse(applicationPortString, NumberStyles.Integer, CultureInfo.InvariantCulture, out var applicationPort) ||
                    applicationPort < ConfigurationConstants.MinPortNumber ||
                    applicationPort > ConfigurationConstants.MaxPortNumber)
                {
                    errorMessage = $"Invalid value \"{applicationPortString}\" provided for startup argument {ConfigurationConstants.ApplicationPortParameter}.";
                    return false;
                }

                configurationValueOverride[ConfigurationConstants.ApplicationPortKey] = applicationPortString;
            }

            if (argument.StartsWith(ConfigurationConstants.DeviceNameParameter, StringComparison.InvariantCultureIgnoreCase))
            {
                if (!TryGetStringArgumentValue(argument, ConfigurationConstants.DeviceNameParameter, out var deviceName, out errorMessage))
                {
                    return false;
                }

                configurationValueOverride[ConfigurationConstants.DeviceNameKey] = deviceName;
            }

            if (argument.Equals(ConfigurationConstants.ServerCertificateThumbprintParameter.TrimEnd(':'), StringComparison.InvariantCultureIgnoreCase))
            {                
                errorMessage = $"Invalid startup argument {argument}. The expected thumbprint argument format is '--httpscertthumbprint:<thumbprint>'.";
                return false;                
            }

            if (argument.StartsWith(ConfigurationConstants.ServerCertificateThumbprintParameter, StringComparison.InvariantCultureIgnoreCase))
            {
                if (!TryGetStringArgumentValue(argument, ConfigurationConstants.ServerCertificateThumbprintParameter, out var thumbprint, out errorMessage))
                {
                    return false;
                }

                if (arguments.Any(arg => arg.StartsWith(ConfigurationConstants.ServerCertificatePathParameter, StringComparison.InvariantCultureIgnoreCase))
                    || arguments.Any(arg => arg.StartsWith(ConfigurationConstants.ServerCertificateKeyPathParameter, StringComparison.InvariantCultureIgnoreCase)))
                {

                    errorMessage = $"Invalid startup arguments. The thumbprint cannot be specified when the certificate path or key path is specified.";
                    return false;
                }

                if (!ServerCertificateProvider.NormalizeThumbprint(thumbprint, out var normalizedThumbprint, out errorMessage))
                {
                    errorMessage = $"Invalid value \"{thumbprint}\" provided for startup argument {ConfigurationConstants.ServerCertificateThumbprintParameter}. {errorMessage}";
                    return false;
                }

                thumbprint = normalizedThumbprint;

                if (!ValidateCertificateStoreLocation(arguments, configurationValueOverride, out errorMessage))
                {
                    return false;
                }

                if (!ValidateCertificateStoreName(arguments, configurationValueOverride, out errorMessage))
                {
                    return false;
                }

                configurationValueOverride[ConfigurationConstants.ServerCertificateSelectionModeKey] = CertificateSelectionMode.Store.ToString();
                commandLineOverridesSelectionMode = true;
                configurationValueOverride[ConfigurationConstants.ServerCertificateThumbprintKey] = thumbprint;
            }

            if ((argument.StartsWith(ConfigurationConstants.ServerCertificatePathParameter, StringComparison.InvariantCultureIgnoreCase)
                || argument.StartsWith(ConfigurationConstants.ServerCertificateKeyPathParameter, StringComparison.InvariantCultureIgnoreCase))
                && !certPathsSet)
            {
                var pathArgument = arguments.LastOrDefault(arg => arg.StartsWith(ConfigurationConstants.ServerCertificatePathParameter, StringComparison.InvariantCultureIgnoreCase));
                var keyPathArgument = arguments.LastOrDefault(arg => arg.StartsWith(ConfigurationConstants.ServerCertificateKeyPathParameter, StringComparison.InvariantCultureIgnoreCase));

                if (pathArgument == null || keyPathArgument == null)
                {
                    var missingArgumentName = pathArgument == null ? ConfigurationConstants.ServerCertificatePathParameter : ConfigurationConstants.ServerCertificateKeyPathParameter;

                    errorMessage = $"Invalid startup arguments. {missingArgumentName} argument is missing. The certificate path must be specified along with the certificate key path.";
                    return false;
                }

                if (!TryGetStringArgumentValue(pathArgument, ConfigurationConstants.ServerCertificatePathParameter, out var certificatePath, out errorMessage))
                {
                    return false;
                }

                if (!TryGetStringArgumentValue(keyPathArgument, ConfigurationConstants.ServerCertificateKeyPathParameter, out var certificateKeyPath, out errorMessage))
                {
                    return false;
                }

                configurationValueOverride[ConfigurationConstants.ServerCertificateSelectionModeKey] = CertificateSelectionMode.Path.ToString();
                commandLineOverridesSelectionMode = true;
                configurationValueOverride[ConfigurationConstants.ServerCertificatePathKey] = certificatePath;
                configurationValueOverride[ConfigurationConstants.ServerCertificateKeyPathKey] = certificateKeyPath;
                certPathsSet = true;
            }

            if (argument.StartsWith(ConfigurationConstants.ServerCertificateValidationModeParameter, StringComparison.InvariantCultureIgnoreCase))
            {
                if (!TryGetStringArgumentValue(argument, ConfigurationConstants.ServerCertificateValidationModeParameter, out var validationModeString, out errorMessage))
                {
                    return false;
                }

                if (!TryParseEnumName<CertificateValidationMode>(validationModeString, out _, out errorMessage))
                {
                    return false;
                }

                configurationValueOverride[ConfigurationConstants.ServerCertificateValidationModeKey] = validationModeString;
            }

            if (!ValidateBooleanArgument(arguments, ConfigurationConstants.HstsEnabledParameter, ConfigurationConstants.HstsEnabledKey, configurationValueOverride, out errorMessage))
            {
                return false;
            }

            if (!ValidateBooleanArgument(arguments, ConfigurationConstants.HstsIncludeSubdomainsParameter, ConfigurationConstants.HstsIncludeSubdomainsKey, configurationValueOverride, out errorMessage))
            {
                return false;
            }

            if (!ValidateBooleanArgument(arguments, ConfigurationConstants.HstsPreloadParameter, ConfigurationConstants.HstsPreloadKey, configurationValueOverride, out errorMessage))
            {
                return false;
            }

            if (argument.StartsWith(ConfigurationConstants.HstsMaxAgeDaysParameter, StringComparison.InvariantCultureIgnoreCase))
            {
                if (!TryGetStringArgumentValue(argument, ConfigurationConstants.HstsMaxAgeDaysParameter, out var hstsMaxAgeDaysString, out errorMessage))
                {
                    return false;
                }

                if (!int.TryParse(hstsMaxAgeDaysString, NumberStyles.Integer, CultureInfo.InvariantCulture, out var _))
                {
                    errorMessage = $"Invalid value '{hstsMaxAgeDaysString}' provided for startup argument {ConfigurationConstants.HstsMaxAgeDaysParameter}. The value must be 0 or greater.";
                    return false;
                }

                configurationValueOverride[ConfigurationConstants.HstsMaxAgeDaysKey] = hstsMaxAgeDaysString;
            }
        }

        return true;
    }

    private static bool IsJsonStringArray(string value)
    {
        try
        {
            return JsonSerializer.Deserialize<string[]>(value) is { } values && values.All(item => item != null);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal static bool TryGetStringArgumentValue(string inputArgument, string argumentName, out string argumentValue, out string errorMessage)
    {
        errorMessage = null;
        argumentValue = inputArgument[argumentName.Length..].Trim();
        if (string.IsNullOrWhiteSpace(argumentValue))
        {
            errorMessage = $"Invalid input provided for startup argument {argumentName}.";
            return false;
        }

        return true;
    }

    private static bool ValidateCertificateStoreLocation(string[] arguments, Dictionary<string, string> configurationValueOverride, out string errorMessage)
    {
        errorMessage = null;
        var storeLocationArgument = arguments.LastOrDefault(arg => arg.StartsWith(ConfigurationConstants.ServerCertificateStoreLocationParameter, StringComparison.InvariantCultureIgnoreCase));

        if (storeLocationArgument == null)
        {
            configurationValueOverride[ConfigurationConstants.ServerCertificateStoreLocationKey] = StoreLocation.LocalMachine.ToString();
            return true;
        }

        if (!TryGetStringArgumentValue(storeLocationArgument, ConfigurationConstants.ServerCertificateStoreLocationParameter, out var storeLocation, out errorMessage))
        {
            return false;
        }

        if (!TryParseEnumName<StoreLocation>(storeLocation, out _, out errorMessage))
        {
            return false;
        }

        configurationValueOverride[ConfigurationConstants.ServerCertificateStoreLocationKey] = storeLocation;
        return true;
    }

    private static bool ValidateCertificateStoreName(string[] arguments, Dictionary<string, string> configurationValueOverride, out string errorMessage)
    {
        errorMessage = null;
        var storeNameArgument = arguments.LastOrDefault(arg => arg.StartsWith(ConfigurationConstants.ServerCertificateStoreNameParameter, StringComparison.InvariantCultureIgnoreCase));

        if (storeNameArgument == null)
        {
            configurationValueOverride[ConfigurationConstants.ServerCertificateStoreNameKey] = StoreName.My.ToString();
            return true;
        }

        if (!TryGetStringArgumentValue(storeNameArgument, ConfigurationConstants.ServerCertificateStoreNameParameter, out var storeName, out errorMessage))
        {
            return false;
        }

        if (!TryParseEnumName<StoreName>(storeName, out _, out errorMessage))
        {
            return false;
        }

        configurationValueOverride[ConfigurationConstants.ServerCertificateStoreNameKey] = storeName;
        return true;
    }

    private static bool ValidateBooleanArgument(string[] arguments, string argumentParameter, string argumentKey, Dictionary<string, string> configurationValueOverride, out string errorMessage)
    {
        errorMessage = null;
        var argument = arguments.LastOrDefault(arg => arg.StartsWith(argumentParameter, StringComparison.InvariantCultureIgnoreCase));

        if (argument != null)
        {
            if (!TryGetStringArgumentValue(argument, argumentParameter, out var argumentValueString, out errorMessage))
            {
                return false;
            }

            if (!bool.TryParse(argumentValueString, out var _))
            {
                errorMessage = $"Invalid value '{argumentValueString}' provided for startup argument {argumentParameter}. The value must be either 'true' or 'false', case-insensitive.";
                return false;
            }

            configurationValueOverride[argumentKey] = argumentValueString;
        }

        return true;
    }

    internal static bool TryParseEnumName<TEnum>(string value, out TEnum result, out string errorMessage) where TEnum : struct, Enum
    {
        result = default;
        errorMessage = null;

        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
        {
            errorMessage = $"Invalid value '{value}' for enum '{typeof(TEnum).Name}'. Numeric values are not accepted; use the enum member name.";
            return false;
        }

        if (!Enum.TryParse(value, ignoreCase: true, out result) || !Enum.IsDefined<TEnum>(result))
        {
            errorMessage = $"Invalid value '{value}' for enum '{typeof(TEnum).Name}'.";
            return false;
        }

        return true;
    }
}
