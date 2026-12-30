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
using System.DirectoryServices.AccountManagement;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using AdapterFramework.Data.Framework.Host.Configuration;
using AdapterFramework.Data.Framework.Host.Helpers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AdapterFramework.Data.Framework.Host.Authentication;

internal class KerberosOptionsStartupValidator : IValidateOptions<AccessAdapterAuthorizationOptions>
{
    private readonly ILogger _systemLogger;
    private readonly IConfiguration _configuration;
    private readonly Func<bool> _isWindows;
    private readonly Func<bool> _isIncomingNtlmDenied;
    private readonly Func<string, WindowsLocalGroupDetails> _localGroupLookup;
    private readonly Func<NetSetupJoinStatus> _joinStatusLookup;
    private readonly Func<ILogger, (bool Resolved, string HostName)> _hostNameResolver;
    private bool domainJoined;

    public KerberosOptionsStartupValidator(
        ILogger systemLogger,
        IConfiguration configuration)
        : this(
            systemLogger,
            configuration,
            isWindows: null)
    {
    }

    internal KerberosOptionsStartupValidator(
        ILogger systemLogger,
        IConfiguration configuration,
        Func<bool> isWindows = null,
        Func<bool> isIncomingNtlmDenied = null,
        Func<string, WindowsLocalGroupDetails> localGroupLookup = null,
        Func<NetSetupJoinStatus> joinStatusLookup = null,
        Func<ILogger, (bool Resolved, string HostName)> hostNameResolver = null)
    {
        _systemLogger = systemLogger;
        _configuration = configuration;

        // Allow alternative lookup methods for unit testing
        _localGroupLookup = localGroupLookup ??
            (OperatingSystem.IsWindows() ? FindLocalGroup : null);
        _isWindows = isWindows ?? OperatingSystem.IsWindows;
        _isIncomingNtlmDenied = isIncomingNtlmDenied ??
            (() => OperatingSystem.IsWindows() && IsIncomingNtlmDenied(_systemLogger));
        _joinStatusLookup = joinStatusLookup ?? GetDomainJoinStatus;
        _hostNameResolver = hostNameResolver ?? ResolveHostName;
    }

    internal enum NetSetupJoinStatus
    {
        Unknown = 0,
        Unjoined,
        WorkgroupName,
        DomainName,
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("Netapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern int NetGetJoinInformation(
            string server, out IntPtr domain, out NetSetupJoinStatus status);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("Netapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern int NetApiBufferFree(IntPtr buffer);

    ValidateOptionsResult IValidateOptions<AccessAdapterAuthorizationOptions>.Validate(string name, AccessAdapterAuthorizationOptions options)
    {
        return ValidateKerberosOptionsWindows(options);
    }

    private void LogWindowsClientDetails()
    {
        var hostResolution = _hostNameResolver(_systemLogger);
        if (!hostResolution.Resolved)
        {
            return;
        }

        if (domainJoined)
        {
            _systemLogger.LogInformation(
                "Expected HTTP SPN for Kerberos: HTTP/{HostName}",
                hostResolution.HostName);
            EdgeSystemHelper.LogKerberosServiceAccountHint(_systemLogger, hostResolution.HostName);
        }
    }

    private ValidateOptionsResult ValidateKerberosOptionsWindows(AccessAdapterAuthorizationOptions options)
    {
        if (!_isWindows())
        {
            return ValidateOptionsResult.Fail("Operating system must be Windows for local Kerberos authentication.");
        }

        NetSetupJoinStatus status = _joinStatusLookup();
        if (status == NetSetupJoinStatus.DomainName)
        {
            domainJoined = true;
        }
        else if (status == NetSetupJoinStatus.Unknown)
        {
            _systemLogger.LogWarning("The adapter host's domain join status is unknown. Windows authentication remains enabled. Local Windows accounts require NTLM to be permitted by Windows policy and membership in the configured adapter authorization group.");
            domainJoined = false;
        }
        else
        {
            _systemLogger.LogWarning("The adapter host is not domain-joined. Windows authentication remains enabled. Local Windows accounts require NTLM to be permitted by Windows policy and membership in the configured adapter authorization group.");
            domainJoined = false;
            if (_isIncomingNtlmDenied())
            {
                _systemLogger.LogWarning("Incoming NTLM traffic is denied by Windows policy and the host is not domain-joined. All Windows authentication requests will fail.");
            }
        }

        // Fail if the local group name or SID is not specified
        if (string.IsNullOrWhiteSpace(options.Kerberos?.LocalGroup?.Name))
        {
            return FailValidation(RequiredValueMessage(
                ConfigurationConstants.KerberosLocalGroupNameKey,
                ConfigurationConstants.KerberosLocalGroupParameter));
        }

        if (string.IsNullOrWhiteSpace(options.Kerberos?.LocalGroup?.Sid))
        {
            return FailValidation(RequiredValueMessage(
                ConfigurationConstants.KerberosLocalGroupSidKey,
                ConfigurationConstants.KerberosLocalGroupSidParameter));
        }

        var nameSourceSuffix = SourceSuffix(
            ConfigurationConstants.KerberosLocalGroupNameKey,
            ConfigurationConstants.KerberosLocalGroupParameter);
        var sidSourceSuffix = SourceSuffix(
            ConfigurationConstants.KerberosLocalGroupSidKey,
            ConfigurationConstants.KerberosLocalGroupSidParameter);

        // The platform guard is injectable for tests; in the code, this is only reachable on Windows
#pragma warning disable CA1416
        SecurityIdentifier configuredSid = null;

        try
        {
            configuredSid = new SecurityIdentifier(options.Kerberos.LocalGroup.Sid);
        }

        catch (ArgumentException ex)
        {
            return FailValidation(
                $"The SID{sidSourceSuffix} is invalid: {ex.Message}");
        }

        try
        {
            var localGroup = _localGroupLookup(options.Kerberos.LocalGroup.Name);

            if (localGroup == null)
            {
                return FailValidation(
                    $"The Windows local security group name " +
                    $"'{options.Kerberos.LocalGroup.Name}'{nameSourceSuffix} does not exist.");
            }
            else if (localGroup.Sid == null)
            {
                return FailValidation(
                    $"The Windows local security group name " +
                    $"'{options.Kerberos.LocalGroup.Name}'{nameSourceSuffix} has no SID.");
            }
            else if (configuredSid == null || !configuredSid.Equals(localGroup.Sid))
            {
                return FailValidation(
                    $"The Windows local security group name '{options.Kerberos.LocalGroup.Name}'{nameSourceSuffix} " +
                    $"resolves to SID '{localGroup.Sid}', which does not match configured SID " +
                    $"'{options.Kerberos.LocalGroup.Sid}'{sidSourceSuffix}.");
            }

            if (localGroup?.HasMembers is false)
            {
                _systemLogger.LogError("The Windows security group " +
                   "{OptionsLocalGroupName} has no members. All Kerberos requests will be denied until members are added.", options.Kerberos.LocalGroup.Name);
            }
        }
        catch (PrincipalException ex)
        {
            return FailValidation(
                $"Unable to validate Windows security group " +
                $"name '{options.Kerberos.LocalGroup.Name}'{nameSourceSuffix}: {ex.Message}");
        }
        catch (UnauthorizedAccessException ex)
        {
            return FailValidation(
                $"Access was denied while validating Windows " +
                $"security group name '{options.Kerberos.LocalGroup.Name}'{nameSourceSuffix}: " +
                ex.Message);
        }
#pragma warning restore CA1416

        LogWindowsClientDetails();
        return ValidateOptionsResult.Success;
    }

    private static NetSetupJoinStatus GetDomainJoinStatus()
    {
        IntPtr buffer = IntPtr.Zero;
        try
        {
            int result = NetGetJoinInformation(null, out buffer, out NetSetupJoinStatus status);
            return result == 0 ? status : NetSetupJoinStatus.Unknown;
        }
        finally
        {
            if (buffer != IntPtr.Zero)
            {
                _ = NetApiBufferFree(buffer);
            }
        }
    }

    [SupportedOSPlatform("windows")]
    private static bool IsIncomingNtlmDenied(ILogger logger)
    {
        try
        {
            // 0 = allow all (default), 1 = deny domain accounts, 2 = deny all accounts
            var value = Microsoft.Win32.Registry.GetValue(
                @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Lsa\MSV1_0",
                "RestrictReceivingNTLMTraffic",
                0);

            return value is int setting && setting == 2;
        }
        catch (Exception)
        {
            logger.LogWarning("Windows incoming NTLM policy could not be determined. Startup will continue.");
            return false;
        }
    }

    private static (bool Resolved, string HostName) ResolveHostName(ILogger logger)
    {
        return HostHelper.TryResolveHostNameWindows(logger, out string hostName)
            ? (true, hostName)
            : (false, string.Empty);
    }

    [SupportedOSPlatform("windows")]
    private WindowsLocalGroupDetails FindLocalGroup(string name)
    {
        using var localContext = new PrincipalContext(ContextType.Machine);
        using var localGroup = GroupPrincipal.FindByIdentity(
            localContext,
            IdentityType.Name,
            name);

        if (localGroup == null)
        {
            return null;
        }

        var sid = localGroup.Sid;
        try
        {
            return new WindowsLocalGroupDetails(
                    sid,
                    localGroup.Members.Count > 0);
        }
        catch (PrincipalException)
        {
            _systemLogger.LogWarning("Windows local security group {LocalGroupName} member count could not be determined. Startup will continue.", name);
            return new WindowsLocalGroupDetails(
                    sid,
                    null);
        }
    }

    private ValidateOptionsResult FailValidation(string message)
    {
        _systemLogger.LogCritical("Kerberos startup validation failed: {Reason}", message);
        return ValidateOptionsResult.Fail(message);
    }

    private string RequiredValueMessage(string configurationKey, string argument)
    {
        if (_configuration?[configurationKey] == null)
        {
            return $"{configurationKey} is required on Windows. Set it in appsettings file or pass {argument}<value>.";
        }

        var source = FindProvider(_configuration, configurationKey);
        var sourceDescription = source == null
            ? "configuration"
            : DescribeSource(source, argument);
        return $"{configurationKey} from {sourceDescription} is blank and is required on Windows.";
    }

    private string SourceSuffix(string configurationKey, string argument)
    {
        var provider = FindProvider(_configuration, configurationKey);
        return provider == null
            ? string.Empty
            : $" from {DescribeSource(provider, argument)}";
    }

    private static string DescribeSource(IConfigurationProvider provider, string argument)
    {
        if (provider is StartupArgumentConfigurationProvider)
        {
            return $"startup argument {argument.TrimEnd(':')}";
        }

        if (provider is JsonConfigurationProvider jsonProvider)
        {
            return jsonProvider.Source.Path;
        }

        return "configuration";
    }

    private static IConfigurationProvider FindProvider(IConfiguration configuration, string key)
    {
        if (configuration is not IConfigurationRoot root)
        {
            return null;
        }

        foreach (var provider in root.Providers.Reverse())
        {
            if (!provider.TryGet(key, out _))
            {
                continue;
            }

            if (provider is ChainedConfigurationProvider chained)
            {
                return FindProvider(chained.Configuration, key) ?? provider;
            }

            return provider;
        }

        return null;
    }
}

internal sealed class WindowsLocalGroupDetails
{
    public WindowsLocalGroupDetails(SecurityIdentifier sid, bool? hasMembers)
    {
        Sid = sid;
        HasMembers = hasMembers;
    }

    public SecurityIdentifier Sid { get; }

    public bool? HasMembers { get; }
}
