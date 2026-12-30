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

namespace AdapterFramework.Data.Framework.Host.Configuration;

internal class StartupArgumentsParser
{
    internal static readonly (string Parameter, string ConfigurationKey)[] KerberosArgumentMappings =
    [
        (ConfigurationConstants.KerberosLocalGroupParameter, ConfigurationConstants.KerberosLocalGroupNameKey),
        (ConfigurationConstants.KerberosLocalGroupSidParameter, ConfigurationConstants.KerberosLocalGroupSidKey),
    ];

    private static readonly string AuthModeArgument = ConfigurationConstants.AuthModeParameter.TrimEnd(':');

    public static bool Parse(string[] arguments, Dictionary<string, string> configurationValueOverride, out string errorMessage, out string warningMessage, out bool commandLineOverridesSelectionMode)
    {
        errorMessage = null;
        warningMessage = null;
        commandLineOverridesSelectionMode = false;
        foreach (var argument in arguments)
        {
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

            if (argument.StartsWith(AuthModeArgument, StringComparison.OrdinalIgnoreCase))
            {
                if (argument.Length == AuthModeArgument.Length || argument[AuthModeArgument.Length] != ':')
                {
                    errorMessage = $"Invalid input provided for startup argument {AuthModeArgument}. Expected {ConfigurationConstants.AuthModeParameter}<mode>.";
                    return false;
                }

                if (!TryGetStringArgumentValue(argument, ConfigurationConstants.AuthModeParameter, out var value, out errorMessage))
                {
                    return false;
                }

                if (!TryParseAuthModeName(value, out var mode))
                {
                    var authModeNames = string.Join(", ", Enum.GetNames<ConfigurationConstants.AuthModeEnum>());
                    errorMessage = $"Invalid value for startup argument {AuthModeArgument}. Use one of: {authModeNames}.";
                    return false;
                }

                configurationValueOverride[ConfigurationConstants.AuthModeKey] = mode.ToString();
            }

            foreach (var (parameter, configurationKey) in KerberosArgumentMappings)
            {
                var parameterName = parameter.TrimEnd(':');
                if (argument.Equals(parameterName, StringComparison.OrdinalIgnoreCase))
                {
                    errorMessage = $"Invalid input provided for startup argument {parameter.TrimEnd(':')}. Expected {parameter}<value>.";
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

                configurationValueOverride[configurationKey] = value;
                break;
            }
        }

        return true;
    }

    internal static bool TryGetStringArgumentValue(string inputArgument, string argumentName, out string argumentValue, out string errorMessage)
    {
        errorMessage = null;
        argumentValue = inputArgument[argumentName.Length..].Trim();
        if (string.IsNullOrWhiteSpace(argumentValue))
        {
            errorMessage = $"Startup argument {argumentName.TrimEnd(':')} requires a value. Expected format: {argumentName}<value>.";
            return false;
        }

        return true;
    }

    private static bool TryParseAuthModeName(string value, out ConfigurationConstants.AuthModeEnum mode)
    {
        return Enum.TryParse(value, ignoreCase: true, out mode) &&
            Enum.IsDefined(mode) &&
            string.Equals(value, mode.ToString(), StringComparison.OrdinalIgnoreCase);
    }
}
