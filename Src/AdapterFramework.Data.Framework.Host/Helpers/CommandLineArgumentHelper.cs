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
using System.Linq;
using Microsoft.Extensions.Configuration;
using AdapterFramework.Data.Framework.Host.Configuration;

namespace AdapterFramework.Data.Framework.Host.Helpers;

internal class CommandLineArgumentHelper
{
    internal static IConfiguration CreateConfiguration(string[] arguments, out string errorMessage, out string warningMessage, out string applicationDataDir, out bool commandLineOverridesSelectionMode)
    {
        warningMessage = null;
        applicationDataDir = null;
        commandLineOverridesSelectionMode = false;
        var configurationBuilder = new ConfigurationBuilder();
        var baseDirectoryName = Path.GetDirectoryName(AppContext.BaseDirectory);
        if (string.IsNullOrWhiteSpace(baseDirectoryName))
        {
            errorMessage = $"{nameof(AppContext.BaseDirectory)} is null or empty.";
            return null;
        }

        configurationBuilder.SetBasePath(baseDirectoryName);
        configurationBuilder.AddJsonFile(GetAppSettingsFileName(arguments), optional: false, reloadOnChange: true);
                
        using (var jsonConfig = (ConfigurationRoot)configurationBuilder.Build())
        {
            applicationDataDir = jsonConfig[ConfigurationConstants.ApplicationDataDirectoryKey];
        }

        var configurationValueOverride = new Dictionary<string, string>();
        string applicationDataDirArgument = arguments.LastOrDefault(arg => arg.StartsWith(ConfigurationConstants.ApplicationDataDirectoryParameter, StringComparison.InvariantCultureIgnoreCase));

        if (applicationDataDirArgument != null)
        {
            if (!StartupArgumentsParser.TryGetStringArgumentValue(applicationDataDirArgument, ConfigurationConstants.ApplicationDataDirectoryParameter, out var applicationDataDirectory, out errorMessage))
            {                
                return null;
            }

            configurationValueOverride[ConfigurationConstants.ApplicationDataDirectoryKey] = applicationDataDirectory;
            applicationDataDir = applicationDataDirectory;
        }

        if (!StartupArgumentsParser.Parse(arguments, configurationValueOverride, out errorMessage, out warningMessage, out commandLineOverridesSelectionMode))
        {
            return null;
        }
        
        configurationBuilder.Add(new StartupArgumentConfigurationSource(configurationValueOverride));
        var configuration = configurationBuilder.Build();

        // Check whether Kerberos arguments are provided with a non-Kerberos authentication mode
        var authMode = configuration[ConfigurationConstants.AuthModeKey]?.Trim();
        if (!string.Equals(authMode, nameof(ConfigurationConstants.AuthModeEnum.Kerberos), StringComparison.OrdinalIgnoreCase))
        {
            var (parameter, _) = StartupArgumentsParser.KerberosArgumentMappings
                .FirstOrDefault(mapping => configurationValueOverride.ContainsKey(mapping.ConfigurationKey));
            if (parameter != null)
            {
                var effectiveMode = string.IsNullOrEmpty(authMode) ? nameof(ConfigurationConstants.AuthModeEnum.None) : authMode;
                errorMessage = $"Startup argument {parameter.TrimEnd(':')} requires authentication mode Kerberos. The current mode is {effectiveMode}.";
                (configuration as IDisposable)?.Dispose();
                return null;
            }
        }

        errorMessage = null;
        return configuration;
    }

    internal static IConfiguration CreateConfiguration(string[] arguments, out string errorMessage)
    {
        return CreateConfiguration(arguments, out errorMessage, out _, out _, out _);
    }

    private static string GetAppSettingsFileName(string[] arguments)
    {
        var appSettingsFile = ConfigurationConstants.DefaultAppSettingsFileName;

        foreach (var argument in arguments)
        {
            if (argument.StartsWith(ConfigurationConstants.InstanceParameter, StringComparison.OrdinalIgnoreCase))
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
}
