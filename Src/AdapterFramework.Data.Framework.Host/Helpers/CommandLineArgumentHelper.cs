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
using System.IO;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Configuration;
using AdapterFramework.Data.Framework.Host.Configuration;
using System.Linq;

namespace AdapterFramework.Data.Framework.Host.Helpers;

internal class CommandLineArgumentHelper
{
    internal static IConfiguration CreateConfiguration(string[] arguments, out string errorMessage, out string applicationDataDir)
    {
        applicationDataDir = null;
        var configurationBuilder = new ConfigurationBuilder();
        var baseDirectoryName = Path.GetDirectoryName(AppContext.BaseDirectory);
        if (string.IsNullOrWhiteSpace(baseDirectoryName))
        {
            errorMessage = $"{nameof(AppContext.BaseDirectory)} is null or empty.";
            return null;
        }

        configurationBuilder.SetBasePath(baseDirectoryName);
        configurationBuilder.AddJsonFile(GetAppSettingsFileName(arguments), optional: false, reloadOnChange: false);

        var jsonConfig = configurationBuilder.Build();
        applicationDataDir = jsonConfig[ConfigurationConstants.ApplicationDataDirectoryKey];

        var configurationValueOverride = new Dictionary<string, string>();
        bool certPathsSet = false;

        foreach (var argument in arguments)
        {
            if (argument.Contains(ConfigurationConstants.ApplicationDataDirectoryParameter, StringComparison.InvariantCultureIgnoreCase))
            {
                if (!TryGetStringArgumentValue(argument, ConfigurationConstants.ApplicationDataDirectoryParameter, out var applicationDataDirectory, out errorMessage))
                {
                    return null;
                }

                configurationValueOverride[ConfigurationConstants.ApplicationDataDirectoryKey] = applicationDataDirectory;
                applicationDataDir = applicationDataDirectory;
            }

            if (argument.Contains(ConfigurationConstants.ApplicationPortParameter, StringComparison.InvariantCultureIgnoreCase))
            {
                var applicationPortString = argument[ConfigurationConstants.ApplicationPortParameter.Length..].Trim();
                if (!int.TryParse(applicationPortString, out var applicationPort) ||
                    applicationPort < ConfigurationConstants.MinPortNumber ||
                    applicationPort > ConfigurationConstants.MaxPortNumber)
                {
                    errorMessage = $"Invalid value \"{applicationPortString}\" provided for startup argument {ConfigurationConstants.ApplicationPortParameter}.";
                    return null;
                }

                configurationValueOverride[ConfigurationConstants.ApplicationPortKey] = applicationPortString;
            }

            if (argument.Contains(ConfigurationConstants.DeviceNameParameter, StringComparison.InvariantCultureIgnoreCase))
            {
                if (!TryGetStringArgumentValue(argument, ConfigurationConstants.DeviceNameParameter, out var deviceName, out errorMessage))
                {
                    return null;
                }

                configurationValueOverride[ConfigurationConstants.DeviceNameKey] = deviceName;
            }

            if (argument.Contains(ConfigurationConstants.ServerCertificateThumbprintParameter, StringComparison.InvariantCultureIgnoreCase))
            {
                if (!TryGetStringArgumentValue(argument, ConfigurationConstants.ServerCertificateThumbprintParameter, out var thumbprint, out errorMessage))
                {
                    return null;
                }

                if (arguments.Any(arg => arg.Contains(ConfigurationConstants.ServerCertificatePathParameter, StringComparison.InvariantCultureIgnoreCase))
                    || arguments.Any(arg => arg.Contains(ConfigurationConstants.ServerCertificateKeyPathParameter, StringComparison.InvariantCultureIgnoreCase)))
                {

                    errorMessage = $"Invalid startup arguments. The thumbprint cannot be specified when the certificate path or key path is specified.";
                    return null;
                }

                thumbprint = ServerCertificateProvider.NormalizeThumbprint(thumbprint);
                if (thumbprint.Length != ConfigurationConstants.CertificateThumbprintLength)
                {
                    errorMessage = $"Invalid value \"{thumbprint}\" provided for startup argument {ConfigurationConstants.ServerCertificateThumbprintParameter}. The thumbprint must be {ConfigurationConstants.CertificateThumbprintLength} characters long.";
                    return null;
                }

                if (!ValidateCertificateStoreLocation(arguments, configurationValueOverride, out errorMessage))
                {
                    return null;
                }

                if (!ValidateCertificateStoreName(arguments, configurationValueOverride, out errorMessage))
                {
                    return null;
                }

                configurationValueOverride[ConfigurationConstants.ServerCertificateSelectionModeKey] = CertificateSelectionMode.Store.ToString();
                configurationValueOverride[ConfigurationConstants.ServerCertificateThumbprintKey] = thumbprint;
            }

            if ((argument.Contains(ConfigurationConstants.ServerCertificatePathParameter, StringComparison.InvariantCultureIgnoreCase)
                || argument.Contains(ConfigurationConstants.ServerCertificateKeyPathParameter, StringComparison.InvariantCultureIgnoreCase))
                && !certPathsSet)
            {
                var pathArgument = arguments.FirstOrDefault(arg => arg.Contains(ConfigurationConstants.ServerCertificatePathParameter, StringComparison.InvariantCultureIgnoreCase));
                var keyPathArgument = arguments.FirstOrDefault(arg => arg.Contains(ConfigurationConstants.ServerCertificateKeyPathParameter, StringComparison.InvariantCultureIgnoreCase));

                if (pathArgument == null || keyPathArgument == null)
                {
                    errorMessage = $"Invalid startup arguments. The certificate path must be specified along with the certificate key path.";
                    return null;
                }

                if (!TryGetStringArgumentValue(pathArgument, ConfigurationConstants.ServerCertificatePathParameter, out var certificatePath, out errorMessage))
                {
                    return null;
                }

                if (!TryGetStringArgumentValue(keyPathArgument, ConfigurationConstants.ServerCertificateKeyPathParameter, out var certificateKeyPath, out errorMessage))
                {
                    return null;
                }

                configurationValueOverride[ConfigurationConstants.ServerCertificateSelectionModeKey] = CertificateSelectionMode.Path.ToString();
                configurationValueOverride[ConfigurationConstants.ServerCertificatePathKey] = certificatePath;
                configurationValueOverride[ConfigurationConstants.ServerCertificateKeyPathKey] = certificateKeyPath;
                certPathsSet = true;
            }

            if (argument.Contains(ConfigurationConstants.ServerCertificateValidationModeParameter, StringComparison.InvariantCultureIgnoreCase))
            {
                if (!TryGetStringArgumentValue(argument, ConfigurationConstants.ServerCertificateValidationModeParameter, out var validationModeString, out errorMessage))
                {
                    return null;
                }

                if (!Enum.TryParse(validationModeString, ignoreCase: true, out CertificateValidationMode _))
                {
                    errorMessage = $"Invalid value '{validationModeString}' provided for startup argument {ConfigurationConstants.ServerCertificateValidationModeParameter}.";
                    return null;
                }

                configurationValueOverride[ConfigurationConstants.ServerCertificateValidationModeKey] = validationModeString;
            }

            if (!ValidateBooleanArgument(arguments, ConfigurationConstants.HstsEnabledParameter, ConfigurationConstants.HstsEnabledKey, configurationValueOverride, out errorMessage))
            {  
                return null;               
            }

            if (!ValidateBooleanArgument(arguments, ConfigurationConstants.HstsIncludeSubdomainsParameter, ConfigurationConstants.HstsIncludeSubdomainsKey, configurationValueOverride, out errorMessage))
            {
                return null;
            }

            if (!ValidateBooleanArgument(arguments, ConfigurationConstants.HstsPreloadParameter, ConfigurationConstants.HstsPreloadKey, configurationValueOverride, out errorMessage))
            {
                return null;
            }

            if (argument.Contains(ConfigurationConstants.HstsMaxAgeDaysParameter, StringComparison.InvariantCultureIgnoreCase))
            {
                if (!TryGetStringArgumentValue(argument, ConfigurationConstants.HstsMaxAgeDaysParameter, out var hstsMaxAgeDaysString, out errorMessage))
                {
                    return null;
                }

                if (!int.TryParse(hstsMaxAgeDaysString, out var _))
                {
                    errorMessage = $"Invalid value '{hstsMaxAgeDaysString}' provided for startup argument {ConfigurationConstants.HstsMaxAgeDaysParameter}. The value must be an integer.";
                    return null;
                }

                configurationValueOverride[ConfigurationConstants.HstsMaxAgeDaysKey] = hstsMaxAgeDaysString;
            }
        }

        configurationBuilder.AddInMemoryCollection(configurationValueOverride);
        errorMessage = null;
        return configurationBuilder.Build();
    }

    private static bool TryGetStringArgumentValue(string inputArgument, string argumentName, out string argumentValue, out string errorMessage)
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

    private static string GetAppSettingsFileName(string[] arguments)
    {
        var appSettingsFile = ConfigurationConstants.DefaultAppSettingsFileName;

        foreach (var argument in arguments)
        {
            if (argument.Contains(ConfigurationConstants.InstanceParameter, StringComparison.InvariantCultureIgnoreCase))
            {
                var instanceId = argument[ConfigurationConstants.InstanceParameter.Length..].TrimEnd();
                if (!instanceId.Equals(ConfigurationConstants.DefaultInstanceId, StringComparison.InvariantCultureIgnoreCase))
                {
                    appSettingsFile = string.Format(CultureInfo.InvariantCulture, ConfigurationConstants.AppSettingsFileTemplate, instanceId);
                }

                break;
            }
        }

        return appSettingsFile;
    }

    private static bool ValidateCertificateStoreLocation(string[] arguments, Dictionary<string, string> configurationValueOverride, out string errorMessage)
    {
        errorMessage = null;
        var storeLocationArgument = arguments.FirstOrDefault(arg => arg.Contains(ConfigurationConstants.ServerCertificateStoreLocationParameter, StringComparison.InvariantCultureIgnoreCase));

        if (storeLocationArgument == null)
        {
            configurationValueOverride[ConfigurationConstants.ServerCertificateStoreLocationKey] = StoreLocation.LocalMachine.ToString();
            return true;
        }
                
        if (!TryGetStringArgumentValue(storeLocationArgument, ConfigurationConstants.ServerCertificateStoreLocationParameter, out var storeLocation, out errorMessage))
        {
            return false;
        }

        if (!Enum.TryParse(storeLocation, ignoreCase: true, out StoreLocation _))
        {
            errorMessage = $"Invalid value \"{storeLocation}\" provided for startup argument {ConfigurationConstants.ServerCertificateStoreLocationParameter}.";
            return false;
        }

        configurationValueOverride[ConfigurationConstants.ServerCertificateStoreLocationKey] = storeLocation;        
        return true;
    }

    private static bool ValidateCertificateStoreName(string[] arguments, Dictionary<string, string> configurationValueOverride, out string errorMessage)
    {
        errorMessage = null;
        var storeNameArgument = arguments.FirstOrDefault(arg => arg.Contains(ConfigurationConstants.ServerCertificateStoreNameParameter, StringComparison.InvariantCultureIgnoreCase));

        if (storeNameArgument == null)
        {
            configurationValueOverride[ConfigurationConstants.ServerCertificateStoreNameKey] = StoreName.My.ToString();
            return true;
        }

        if (!TryGetStringArgumentValue(storeNameArgument, ConfigurationConstants.ServerCertificateStoreNameParameter, out var storeName, out errorMessage))
        {
            return false;
        }

        if (!Enum.TryParse(storeName, ignoreCase: true, out StoreName _))
        {
            errorMessage = $"Invalid value \"{storeName}\" provided for startup argument {ConfigurationConstants.ServerCertificateStoreNameParameter}.";
            return false;
        }

        configurationValueOverride[ConfigurationConstants.ServerCertificateStoreNameKey] = storeName;
        return true;
    }

    private static bool ValidateBooleanArgument(string[] arguments, string argumentParameter, string argumentKey, Dictionary<string, string> configurationValueOverride, out string errorMessage)
    {
        errorMessage = null;
        var argument = arguments.FirstOrDefault(arg => arg.Contains(argumentParameter, StringComparison.InvariantCultureIgnoreCase));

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
}
