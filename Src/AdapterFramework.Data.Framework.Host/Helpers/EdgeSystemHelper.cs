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
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Principal;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using AdapterFramework.Data.Framework.Abstractions.Constants;
using AdapterFramework.Data.Framework.Host.Configuration;
using AdapterFramework.Data.Framework.Host.Utilities;
using AdapterFramework.Data.Framework.Messages.Awaitable;
using static AdapterFramework.Data.Framework.Host.Configuration.ConfigurationConstants;
using Directory = System.IO.Directory;
using IConfigurationProvider = AdapterFramework.Data.Framework.Abstractions.Configuration.IConfigurationProvider;

namespace AdapterFramework.Data.Framework.Host.Helpers;

public static class EdgeSystemHelper
{
    #region Internal Methods

    internal static void ExitWhenBetaTimeoutExpired(DateTime? betaTimeoutDate, ILogger edgeSystemLogger)
    {
        if (BetaTimeout.HasExpiredAndLogTimeoutMessage(betaTimeoutDate, edgeSystemLogger))
        {
            Environment.Exit(0);
        }
    }

    internal static int GetPortNumber(IConfiguration configuration)
    {
        var portNumber = configuration.GetValue<int>(ConfigurationConstants.ApplicationPortKey);

        if (portNumber < ConfigurationConstants.MinPortNumber || portNumber > ConfigurationConstants.MaxPortNumber)
        {
            throw new ArgumentException($"Invalid port number '{portNumber}' specified in appSettings file. Port must be in the range of [{ConfigurationConstants.MinPortNumber},{ConfigurationConstants.MaxPortNumber}].");
        }

        return portNumber;
    }

    internal static void UpdateConfigurationByAuthMode(IConfiguration configuration, ILogger logger)
    {
        var authMode = configuration.GetValue<string>(AuthModeKey);
        var parsedAuthMode = AuthModeEnum.None;

        if (string.IsNullOrWhiteSpace(authMode))
        {
            logger.LogWarning("Authentication mode is not configured. Authentication is disabled.");
        }
        else if (!Enum.TryParse(authMode, true, out parsedAuthMode))
        {
            throw new ApplicationSettingsException($"Invalid authentication mode '{authMode}'. Allowed modes are {string.Join(", ", Enum.GetNames<AuthModeEnum>())}.");
        }

        // If authentication mode is None, use the loopback address
        if (parsedAuthMode == AuthModeEnum.None)
        {
            if (string.IsNullOrWhiteSpace(configuration[ApplicationBindAddressKey]))
            {
                logger.LogWarning($"Authentication mode is None, and the bind address is not configured. The adapter will listen only on {LoopbackBindAddr}.");
            }
            else if (configuration[ApplicationBindAddressKey] != LoopbackBindAddr)
            {
                logger.LogWarning($"Authentication mode is None, but the bind address is {configuration[ApplicationBindAddressKey]}. The adapter will listen only on {LoopbackBindAddr} instead.");
            }

            configuration[ApplicationBindAddressKey] = LoopbackBindAddr;
        }
        else if (string.IsNullOrWhiteSpace(configuration[ApplicationBindAddressKey]))
        {
            // If bind address is not set and authentication mode is not None, default to the wildcard address
            configuration[ApplicationBindAddressKey] = WildcardBindAddr;
        }
    }

    internal static IPAddress GetBindAddress(IConfiguration configuration)
    {
        var bindAddress = configuration.GetValue<string>(ConfigurationConstants.ApplicationBindAddressKey);

        if (string.IsNullOrWhiteSpace(bindAddress))
        {
            throw new ApplicationSettingsException($"{ConfigurationConstants.ApplicationBindAddressKey} is not configured.");
        }

        bindAddress = bindAddress.Trim();

        if (!IPAddress.TryParse(bindAddress, out IPAddress? ip))
        {
            IPAddress[] resolvedAddresses = null;
            try
            {
                resolvedAddresses = Dns.GetHostAddresses(bindAddress, AddressFamily.InterNetwork);
            }
            catch (Exception ex)
            {
                throw new ApplicationSettingsException($"{ConfigurationConstants.ApplicationBindAddressKey} '{bindAddress}' is not a valid IP address and could not be resolved as a hostname.", ex);
            }

            if (resolvedAddresses == null || resolvedAddresses.Length == 0)
            {
                throw new ApplicationSettingsException($"{ConfigurationConstants.ApplicationBindAddressKey} '{bindAddress}' resolved to no IPv4 addresses.");
            }

            return resolvedAddresses[0];
        }

        if (ip.AddressFamily != AddressFamily.InterNetwork)
        {
            throw new ApplicationSettingsException($"{ConfigurationConstants.ApplicationBindAddressKey} '{bindAddress}' must be an IPv4 address.");
        }

        return ip;
    }

    internal static int GetMaxActiveAwaitableScopes(IConfiguration configuration)
    {
        var maxActiveScopes = configuration.GetValue(ConfigurationConstants.MaxActiveAwaitableScopesKey, OmfAwaitableCoordinator.DefaultMaxActiveScopes);

        if (maxActiveScopes < 1)
        {
            throw new ArgumentException($"Invalid maximum number of active awaitable scopes '{maxActiveScopes}' specified in appSettings file. It must be at least 1.");
        }

        return maxActiveScopes;
    }

    internal static void LogKerberosServiceAccountHint(ILogger logger, string hostName)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var accountName = identity.Name;
            if (string.IsNullOrWhiteSpace(accountName) || IsMachineManagedAccount(identity, accountName))
            {
                return;
            }

            logger.LogWarning(
                "The service is running as {AccountName}. To enable Kerberos for {HostName}, register the expected SPN with: setspn -S HTTP/{HostName} {AccountName}",
                accountName,
                hostName,
                hostName,
                accountName);
        }
        catch (Exception ex)
        {
            logger.LogWarning("Failed to determine running service account. Exception: {Exception}", ex);
            return;
        }
    }

    internal static void PerformSystemReset(IConfigurationProvider configurationProvider)
    {
        try
        {
            var commonApplicationDataPath = configurationProvider.GetCommonApplicationDataDirectoryPath();

            var directoriesToDelete = Directory.GetDirectories(commonApplicationDataPath)
                .Where(s => !s.EndsWith(EdgeSystemConstants.ConfigurationDirectoryName, StringComparison.InvariantCulture));

            var configurationDirectoryInfo =
                new DirectoryInfo(Path.Combine(commonApplicationDataPath, EdgeSystemConstants.ConfigurationDirectoryName));

            foreach (var configurationFile in configurationDirectoryInfo.GetFiles())
            {
                try
                {
                    File.Delete(configurationFile.FullName);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Unable to delete file {configurationFile.FullName} during a system reset.  Message: {ex.Message}.");
                }
            }

            foreach (var directory in directoriesToDelete)
            {
                try
                {
                    Directory.Delete(directory, true);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Unable to delete directory {directory} during a system reset.  Message: {ex.Message}.");
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Unable to perform system level reset. Message: {ex.Message}.");
        }
        finally
        {
            configurationProvider.DeleteConfiguration(EdgeSystemConstants.SystemComponentId, EdgeSystemConstants.SystemLevelResetMarkerFile);
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static bool IsMachineManagedAccount(WindowsIdentity identity, string accountName)
    {
        return identity.User?.IsWellKnown(WellKnownSidType.LocalSystemSid) == true
            || identity.User?.IsWellKnown(WellKnownSidType.NetworkServiceSid) == true
            || identity.User?.IsWellKnown(WellKnownSidType.LocalServiceSid) == true
            || accountName.StartsWith(@"NT SERVICE\", StringComparison.OrdinalIgnoreCase)
            || accountName.StartsWith(@"NT AUTHORITY\", StringComparison.OrdinalIgnoreCase);
    }

    #endregion
}
