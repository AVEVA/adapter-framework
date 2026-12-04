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
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using AdapterFramework.Data.Framework.Host.Configuration;
using AdapterFramework.Data.Framework.Host.Helpers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AdapterFramework.Data.Framework.Host.Authentication;

internal class KerberosOptionsStartupValidator : IValidateOptions<AccessAdapterAuthorizationOptions>
{
    private readonly ILogger _systemLogger;
    private readonly IConfiguration _configuration;
    private readonly Func<bool> _isWindows;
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
            OperatingSystem.IsWindows,
            OperatingSystem.IsWindows() ? FindLocalGroup : null,
            GetDomainJoinStatus,
            ResolveHostName)
    {
    }

    internal KerberosOptionsStartupValidator(
        ILogger systemLogger,
        IConfiguration configuration,
        Func<bool> isWindows = null,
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

        int port = EdgeSystemHelper.GetPortNumber(_configuration);
        _systemLogger.LogInformation(
            "Client URL: https://{HostName}:{Port}/",
            hostResolution.HostName,
            port);
        if (domainJoined)
        {
            _systemLogger.LogInformation(
                "Expected HTTP SPN for Kerberos: HTTP/{HostName}",
                hostResolution.HostName);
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
        }

        // Fail if the local group name or SID is not specified
        if (string.IsNullOrWhiteSpace(options.LocalGroup.Name))
        {
            return ValidateOptionsResult.Fail($"{ConfigurationConstants.KerberosLocalGroupNameKey} is required on Windows.");
        }
        if (string.IsNullOrWhiteSpace(options.LocalGroup.Sid))
        {
            return ValidateOptionsResult.Fail(
                $"{ConfigurationConstants.KerberosLocalGroupSidKey} is required on Windows.");
        }

        // The platform guard is injectable for tests; in the code, this is only reachable on Windows
#pragma warning disable CA1416
        SecurityIdentifier configuredSid = null;

        try
        {
            configuredSid = new SecurityIdentifier(options.LocalGroup.Sid);
        }

        catch (ArgumentException ex)
        {
            return ValidateOptionsResult.Fail(
                $"The configured SID is invalid: " + ex.Message);
        }

        try
        {
            var localGroup = _localGroupLookup(options.LocalGroup.Name);

            if (localGroup == null)
            {
                return ValidateOptionsResult.Fail(
                    $"The Windows local security group " +
                    $"'{options.LocalGroup.Name}' does not exist.");
            }
            else if (localGroup.Sid == null)
            {
                return ValidateOptionsResult.Fail(
                    $"The Windows local security group " +
                    $"'{options.LocalGroup.Name}' has no SID.");
            }
            else if (configuredSid == null || !configuredSid.Equals(localGroup.Sid))
            {
                return ValidateOptionsResult.Fail(
                    $"The Windows local security group " +
                    $"'{options.LocalGroup.Name}' SID does not match the configured SID.");
            }

            if (!localGroup.HasMembers)
            {
                _systemLogger.LogError("The Windows security group " +
                   "{OptionsLocalGroupName} has no members. All Kerberos requests will be denied until members are added.", options.LocalGroup.Name);
            }
        }
        catch (PrincipalException ex)
        {
            return ValidateOptionsResult.Fail(
                $"Unable to validate Windows security group " +
                $"'{options.LocalGroup.Name}': {ex.Message}");
        }
        catch (UnauthorizedAccessException ex)
        {
            return ValidateOptionsResult.Fail(
                $"Access was denied while validating Windows " +
                $"security group '{options.LocalGroup.Name}': " +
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

    private static (bool Resolved, string HostName) ResolveHostName(ILogger logger)
    {
        return HostHelper.TryResolveHostNameWindows(logger, out string hostName)
            ? (true, hostName)
            : (false, string.Empty);
    }

    [SupportedOSPlatform("windows")]
    private static WindowsLocalGroupDetails FindLocalGroup(string name)
    {
        using var localContext = new PrincipalContext(ContextType.Machine);
        using var localGroup = GroupPrincipal.FindByIdentity(
            localContext,
            IdentityType.Name,
            name);

        return localGroup == null
            ? null
            : new WindowsLocalGroupDetails(
                localGroup.Sid,
                localGroup.Members.Count > 0);
    }
}

internal sealed class WindowsLocalGroupDetails
{
    public WindowsLocalGroupDetails(SecurityIdentifier sid, bool hasMembers)
    {
        Sid = sid;
        HasMembers = hasMembers;
    }

    public SecurityIdentifier Sid { get; }

    public bool HasMembers { get; }
}
