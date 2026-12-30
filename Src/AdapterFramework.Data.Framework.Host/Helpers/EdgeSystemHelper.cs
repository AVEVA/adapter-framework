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

    internal static IPAddress GetBindAddress(IConfiguration configuration)
    {
        return GetBindAddress(configuration, hostName => Dns.GetHostAddresses(hostName, AddressFamily.InterNetwork));
    }

    internal static IPAddress GetBindAddress(IConfiguration configuration, Func<string, IPAddress[]> resolveHostAddresses)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(resolveHostAddresses);

        var bindAddress = configuration.GetValue<string>(ConfigurationConstants.ApplicationBindAddressKey);

        if (string.IsNullOrWhiteSpace(bindAddress))
        {
            bindAddress = ConfigurationConstants.DefaultBindAddress;
        }

        bindAddress = bindAddress.Trim();

        if (!IPAddress.TryParse(bindAddress, out IPAddress? ip))
        {
            IPAddress[] resolvedAddresses = null;
            try
            {
                resolvedAddresses = resolveHostAddresses(bindAddress);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"{ConfigurationConstants.ApplicationBindAddressKey} '{bindAddress}' is not a valid IP address and could not be resolved as a hostname.", ex);
            }

            if (resolvedAddresses == null || resolvedAddresses.Length == 0)
            {
                throw new InvalidOperationException($"{ConfigurationConstants.ApplicationBindAddressKey} '{bindAddress}' resolved to no IPv4 addresses.");
            }

            resolvedAddresses = resolvedAddresses
                .Where(address => address.AddressFamily == AddressFamily.InterNetwork)
                .ToArray();

            if (resolvedAddresses.Length == 0)
            {
                throw new InvalidOperationException($"{ConfigurationConstants.ApplicationBindAddressKey} '{bindAddress}' resolved to no IPv4 addresses.");
            }

            if (resolvedAddresses.Length > 1)
            {
                throw new InvalidOperationException($"{ConfigurationConstants.ApplicationBindAddressKey} '{bindAddress}' resolved to multiple IPv4 addresses ({string.Join(", ", resolvedAddresses.Select(a => a.ToString()))}). Specify a single IP address.");
            }

            return resolvedAddresses[0];
        }

        if (ip.AddressFamily != AddressFamily.InterNetwork)
        {
            throw new InvalidOperationException($"{ConfigurationConstants.ApplicationBindAddressKey} '{bindAddress}' must be an IPv4 address.");
        }

        return ip;
    }

    internal static int GetHttpsPort(IConfiguration configuration)
    {
        var httpsSettings = configuration.GetSection(ConfigurationConstants.ApplicationHttpsSettingsKey).Get<HttpsSettings>();
        if (httpsSettings == null)
        {
            throw new InvalidOperationException($"{ConfigurationConstants.ApplicationHttpsSettingsKey} is not configured.");
        }

        if (httpsSettings.Port == 0)
        {
            throw new InvalidOperationException($"{ConfigurationConstants.ApplicationPortKey} is not configured.");
        }

        var httpsPort = httpsSettings.Port;
        if (httpsPort < ConfigurationConstants.MinPortNumber || httpsPort > ConfigurationConstants.MaxPortNumber)
        {
            throw new InvalidOperationException($"{ConfigurationConstants.ApplicationPortKey} '{httpsPort}' is invalid. It must be between {ConfigurationConstants.MinPortNumber} and {ConfigurationConstants.MaxPortNumber}.");
        }

        return httpsPort;
    }

    internal static ServerCertificateSettings GetServerCertificateSettings(IConfiguration configuration)
    {
        var httpsSettings = configuration.GetSection(ConfigurationConstants.ApplicationHttpsSettingsKey).Get<HttpsSettings>();

        return httpsSettings?.ServerCertificate;
    }

    internal static HstsSettings GetHstsSettings(IConfiguration configuration)
    {
        HstsSettings hstsSettings;
        try
        {
            hstsSettings = configuration.GetSection(ConfigurationConstants.ApplicationHstsSettingsKey)
                .Get<HstsSettings>(options => options.ErrorOnUnknownConfiguration = true) ?? new HstsSettings();
        }
        catch (InvalidOperationException ex)
        {
            throw new InvalidOperationException($"{ConfigurationConstants.ApplicationHstsSettingsKey} contains an unknown, misspelled or invalid setting: {ex.Message}", ex);
        }

        if (hstsSettings.MaxAgeDays is < 0 or > ConfigurationConstants.MaxHstsMaxAgeDays)
        {
            throw new InvalidOperationException($"{ConfigurationConstants.HstsMaxAgeDaysKey} '{hstsSettings.MaxAgeDays}' is invalid. It must be between 0 and {ConfigurationConstants.MaxHstsMaxAgeDays}.");
        }

        return hstsSettings;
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
