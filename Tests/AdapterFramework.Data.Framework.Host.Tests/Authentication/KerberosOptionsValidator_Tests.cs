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
using System.IO;
using System.Runtime.Versioning;
using System.Security.Principal;
using AdapterFramework.Data.Framework.Host.Authentication;
using AdapterFramework.Data.Framework.Host.Configuration;
using AdapterFramework.Data.Framework.Host.Helpers;
using AdapterFramework.Data.Framework.Host.Tests.Helpers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;

namespace AdapterFramework.Data.Framework.Host.Tests.Authentication;

public class KerberosOptionsValidator_Tests
{
    private const string KerberosLocalGroupParameter = ConfigurationConstants.KerberosLocalGroupParameter;
    private const string KerberosLocalGroupSidParameter = ConfigurationConstants.KerberosLocalGroupSidParameter;
    private const string FileGroupName = "File Group";
    private const string FileGroupSid = "S-1-1-0";
    private const string FileGroupAppSettingsContent =
        "{\"ApplicationSettings\":{\"Authentication\":{\"Mode\":\"Kerberos\"},\"Authorization\":{\"AccessAdapter\":{\"Kerberos\":{" +
        "\"LocalGroup\":{\"Name\":\"" + FileGroupName + "\",\"Sid\":\"" + FileGroupSid + "\"}}}}}}";
    private const string AppSettingsSource = ConfigurationConstants.DefaultAppSettingsFileName;
    private static readonly string NameArgumentSource = $"startup argument {KerberosLocalGroupParameter.TrimEnd(':')}";
    private static readonly string SidArgumentSource = $"startup argument {KerberosLocalGroupSidParameter.TrimEnd(':')}";

    [Fact]
    public void Validate_MissingLocalGroupName_Fails()
    {
        var options = new AccessAdapterAuthorizationOptions();
        options.Kerberos.LocalGroup.Sid = "S-1-5-21-1";

        var result = Validate(options);

        Assert.False(result.Succeeded);
        Assert.Contains(
            OperatingSystem.IsWindows()
                ? "LocalGroup:Name is required"
                : "Operating system must be Windows",
            result.FailureMessage,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Validate_MissingLocalGroupSid_Fails()
    {
        var options = new AccessAdapterAuthorizationOptions();
        options.Kerberos.LocalGroup.Name = "Adapter API Users";

        var result = Validate(options);

        Assert.False(result.Succeeded);
        Assert.Contains(
            OperatingSystem.IsWindows()
                ? "LocalGroup:Sid is required"
                : "Operating system must be Windows",
            result.FailureMessage,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Validate_InvalidLocalGroupSid_Fails()
    {
        var options = new AccessAdapterAuthorizationOptions();
        options.Kerberos.LocalGroup.Name = "Adapter API Users";
        options.Kerberos.LocalGroup.Sid = "not-a-sid";

        var result = Validate(options);

        Assert.False(result.Succeeded);
        Assert.Contains(
            OperatingSystem.IsWindows()
                ? "The SID is invalid"
                : "Operating system must be Windows",
            result.FailureMessage,
            StringComparison.OrdinalIgnoreCase);
    }

    [WindowsFact]
    [SupportedOSPlatform("windows")]
    public void Validate_MissingLocalGroup_Fails()
    {
        var options = new AccessAdapterAuthorizationOptions();
        options.Kerberos.LocalGroup.Name = "AdapterFramework-Missing";
        options.Kerberos.LocalGroup.Sid = "S-1-5-21-1";
        var localGroupLookup = new Mock<Func<string, WindowsLocalGroupDetails>>();
        localGroupLookup
            .Setup(lookup => lookup(options.Kerberos.LocalGroup.Name))
            .Returns((WindowsLocalGroupDetails)null);

        var result = Validate(options, localGroupLookup.Object);

        Assert.False(result.Succeeded);
        Assert.Contains("does not exist", result.FailureMessage, StringComparison.OrdinalIgnoreCase);
    }

    [WindowsFact]
    [SupportedOSPlatform("windows")]
    public void Validate_LocalGroupSidMismatch_Fails()
    {
        var options = new AccessAdapterAuthorizationOptions();
        options.Kerberos.LocalGroup.Name = "Adapter API Users";
        options.Kerberos.LocalGroup.Sid = "S-1-1-0";
        var localGroupLookup = new Mock<Func<string, WindowsLocalGroupDetails>>();
        localGroupLookup
            .Setup(lookup => lookup(options.Kerberos.LocalGroup.Name))
            .Returns(new WindowsLocalGroupDetails(
                new SecurityIdentifier("S-1-5-21-1-1-1-1"),
                hasMembers: true));

        var result = Validate(options, localGroupLookup.Object);

        Assert.False(result.Succeeded);
        Assert.Contains("does not match configured SID", result.FailureMessage, StringComparison.OrdinalIgnoreCase);
    }

    [WindowsFact]
    [SupportedOSPlatform("windows")]
    public void Validate_ArgumentOverrides_ValidatesEffectiveNameAndSid()
    {
        var instanceId = Guid.NewGuid().ToString("N");
        var instanceArgument = $"--instance:{instanceId}";
        var appSettingsFilePath = Path.Combine(AppContext.BaseDirectory, $"appsettings.{instanceId}.json");
        try
        {
            File.WriteAllText(appSettingsFilePath, FileGroupAppSettingsContent);
            const string overrideName = "Override Group";
            const string overrideSid = "S-1-5-32-544";

            using var overriddenConfiguration = (ConfigurationRoot)CreateConfiguration(
                instanceArgument,
                $"{KerberosLocalGroupParameter}{overrideName}",
                $"{KerberosLocalGroupSidParameter}{overrideSid}");
            var options = BindOptions(overriddenConfiguration);
            var lookup = new Mock<Func<string, WindowsLocalGroupDetails>>();
            lookup.Setup(x => x(overrideName))
                .Returns(new WindowsLocalGroupDetails(new SecurityIdentifier(overrideSid), true));
            Assert.True(Validate(options, lookup.Object).Succeeded);

            lookup.Setup(x => x(overrideName))
                .Returns(new WindowsLocalGroupDetails(new SecurityIdentifier(FileGroupSid), true));
            Assert.Contains("does not match configured SID", Validate(options, lookup.Object).FailureMessage, StringComparison.OrdinalIgnoreCase);

            using var invalidConfiguration = (ConfigurationRoot)CreateConfiguration(
                instanceArgument,
                $"{KerberosLocalGroupParameter}{overrideName}",
                $"{KerberosLocalGroupSidParameter}invalid");
            Assert.Contains(
                $"SID from {SidArgumentSource} is invalid",
                ValidateConfiguration(invalidConfiguration, lookup.Object),
                StringComparison.OrdinalIgnoreCase);

            using var missingConfiguration = (ConfigurationRoot)CreateConfiguration(instanceArgument, $"{KerberosLocalGroupParameter}Missing Group");
            var missingOptions = BindOptions(missingConfiguration);
            Assert.Contains("does not exist", Validate(missingOptions, lookup.Object).FailureMessage, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (File.Exists(appSettingsFilePath))
            {
                File.Delete(appSettingsFilePath);
            }
        }
    }

    [WindowsFact]
    [SupportedOSPlatform("windows")]
    public void Validate_ChainedConfiguration_ReportsWinningSources()
    {
        var appSettingsFilePath = AppContext.BaseDirectory + "appsettings.json";
        try
        {
            File.WriteAllText(appSettingsFilePath, FileGroupAppSettingsContent);

            var lookup = new Mock<Func<string, WindowsLocalGroupDetails>>();
            lookup.Setup(x => x(FileGroupName))
                .Returns(new WindowsLocalGroupDetails(new SecurityIdentifier("S-1-5-32-544"), true));
            const string nameArgument = $"{KerberosLocalGroupParameter}{FileGroupName}";
            const string sidArgument = $"{KerberosLocalGroupSidParameter}{FileGroupSid}";

            AssertSourceDescriptions(CreateChainedConfiguration(), lookup.Object, AppSettingsSource, AppSettingsSource);
            AssertSourceDescriptions(CreateChainedConfiguration(nameArgument), lookup.Object, NameArgumentSource, AppSettingsSource);
            AssertSourceDescriptions(CreateChainedConfiguration(sidArgument), lookup.Object, AppSettingsSource, SidArgumentSource);
            AssertSourceDescriptions(CreateChainedConfiguration(nameArgument, sidArgument), lookup.Object, NameArgumentSource, SidArgumentSource);

            var higherPriorityConfiguration = new ConfigurationBuilder()
                .AddConfiguration(CreateChainedConfiguration(nameArgument, sidArgument))
                .AddInMemoryCollection(new Dictionary<string, string>
                {
                    [ConfigurationConstants.KerberosLocalGroupNameKey] = FileGroupName,
                })
                .Build();
            AssertSourceDescriptions(higherPriorityConfiguration, lookup.Object, "configuration", SidArgumentSource);

            var invalid = ValidateConfiguration(CreateChainedConfiguration($"{KerberosLocalGroupSidParameter}invalid"), lookup.Object);
            Assert.Contains($"SID from {SidArgumentSource} is invalid", invalid, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (File.Exists(appSettingsFilePath))
            {
                File.Delete(appSettingsFilePath);
            }
        }
    }

    [WindowsFact]
    [SupportedOSPlatform("windows")]
    public void Validate_MissingAndBlankValues_ReportsSettingAndSource()
    {
        AssertUnsetSource(
            null,
            "S-1-5-32-544",
            $"{ConfigurationConstants.KerberosLocalGroupNameKey} is required on Windows.");
        AssertUnsetSource(
            "   ",
            "S-1-5-32-544",
            $"{ConfigurationConstants.KerberosLocalGroupNameKey} from configuration is blank");
        AssertUnsetSource(
            "Administrators",
            null,
            $"{ConfigurationConstants.KerberosLocalGroupSidKey} is required on Windows.");
        AssertUnsetSource(
            "Administrators",
            "   ",
            $"{ConfigurationConstants.KerberosLocalGroupSidKey} from configuration is blank");
    }

    private static void AssertUnsetSource(string name, string sid, string expectedSource)
    {
        var values = new Dictionary<string, string>();
        if (name != null)
        {
            values[ConfigurationConstants.KerberosLocalGroupNameKey] = name;
        }

        if (sid != null)
        {
            values[ConfigurationConstants.KerberosLocalGroupSidKey] = sid;
        }

        var configuration = new ConfigurationBuilder()
            .AddConfiguration(new ConfigurationBuilder().AddInMemoryCollection(values).Build())
            .Build();
        var failureMessage = ValidateConfiguration(configuration, Mock.Of<Func<string, WindowsLocalGroupDetails>>());

        Assert.Contains(expectedSource, failureMessage, StringComparison.Ordinal);
    }

    private static IConfiguration CreateChainedConfiguration(params string[] arguments)
    {
        return new ConfigurationBuilder()
            .AddConfiguration(new ConfigurationBuilder().AddConfiguration(CreateConfiguration(arguments)).Build())
            .Build();
    }

    private static IConfiguration CreateConfiguration(params string[] arguments)
    {
        var configuration = CommandLineArgumentHelper.CreateConfiguration(arguments, out var error);
        Assert.Null(error);
        return configuration;
    }

    private static AccessAdapterAuthorizationOptions BindOptions(IConfiguration configuration)
    {
        var options = new AccessAdapterAuthorizationOptions();
        configuration.GetSection(AccessAdapterAuthorizationOptions.SectionName).Bind(options);
        return options;
    }

    private static void AssertSourceDescriptions(
        IConfiguration configuration,
        Func<string, WindowsLocalGroupDetails> localGroupLookup,
        string expectedNameSource,
        string expectedSidSource)
    {
        var failureMessage = ValidateConfiguration(configuration, localGroupLookup);
        Assert.Contains(
            $"local security group name '{configuration[ConfigurationConstants.KerberosLocalGroupNameKey]}' from {expectedNameSource}",
            failureMessage,
            StringComparison.Ordinal);
        Assert.Contains(
            $"configured SID '{configuration[ConfigurationConstants.KerberosLocalGroupSidKey]}' from {expectedSidSource}",
            failureMessage,
            StringComparison.Ordinal);
    }

    private static string ValidateConfiguration(IConfiguration configuration, Func<string, WindowsLocalGroupDetails> localGroupLookup)
    {
        return Validate(BindOptions(configuration), localGroupLookup, configuration).FailureMessage;
    }

    private static ValidateOptionsResult Validate(
        AccessAdapterAuthorizationOptions options,
        Func<string, WindowsLocalGroupDetails> localGroupLookup = null,
        IConfiguration configuration = null)
    {
        IValidateOptions<AccessAdapterAuthorizationOptions> validator =
            localGroupLookup == null
                ? new KerberosOptionsStartupValidator(
                    NullLogger.Instance,
                    configuration ?? new ConfigurationBuilder().Build())
                : new KerberosOptionsStartupValidator(
                    NullLogger.Instance,
                    configuration ?? new ConfigurationBuilder().Build(),
                    localGroupLookup: localGroupLookup);

        return validator.Validate(Options.DefaultName, options);
    }
}
