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
        var instance = Guid.NewGuid().ToString("N");
        var path = WriteAppSettingsFile(
            instance,
            "{\"ApplicationSettings\":{\"Authorization\":{\"AccessAdapter\":{\"Kerberos\":{" +
            "\"LocalGroup\":{\"Name\":\"File Group\",\"Sid\":\"S-1-1-0\"}}}}}}");
        try
        {
            var options = BindOptions(CreateConfiguration(
                instance,
                "--kerberoslocalgroup:Override Group",
                "--kerberoslocalgroupsid:S-1-5-32-544"));
            var lookup = new Mock<Func<string, WindowsLocalGroupDetails>>();
            lookup.Setup(x => x("Override Group"))
                .Returns(new WindowsLocalGroupDetails(new SecurityIdentifier("S-1-5-32-544"), true));
            Assert.True(Validate(options, lookup.Object).Succeeded);

            lookup.Setup(x => x("Override Group"))
                .Returns(new WindowsLocalGroupDetails(new SecurityIdentifier("S-1-1-0"), true));
            Assert.Contains("does not match configured SID", Validate(options, lookup.Object).FailureMessage, StringComparison.OrdinalIgnoreCase);

            var invalidConfiguration = CreateConfiguration(
                instance,
                "--kerberoslocalgroup:Override Group",
                "--kerberoslocalgroupsid:invalid");
            Assert.Contains(
                "SID from startup argument --kerberoslocalgroupsid is invalid",
                ValidateConfiguration(invalidConfiguration, lookup.Object),
                StringComparison.OrdinalIgnoreCase);

            var missingOptions = BindOptions(CreateConfiguration(instance, "--kerberoslocalgroup:Missing Group"));
            Assert.Contains("does not exist", Validate(missingOptions, lookup.Object).FailureMessage, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            DeleteAppSettingsFile(path);
        }
    }

    [WindowsFact]
    [SupportedOSPlatform("windows")]
    public void Validate_ChainedConfiguration_ReportsWinningSources()
    {
        var instance = Guid.NewGuid().ToString("N");
        var path = WriteAppSettingsFile(
            instance,
            "{\"ApplicationSettings\":{\"Authorization\":{\"AccessAdapter\":{\"Kerberos\":{" +
            "\"LocalGroup\":{\"Name\":\"File Group\",\"Sid\":\"S-1-1-0\"}}}}}}");
        try
        {
            var lookup = new Mock<Func<string, WindowsLocalGroupDetails>>();
            lookup.Setup(x => x("File Group"))
                .Returns(new WindowsLocalGroupDetails(new SecurityIdentifier("S-1-5-32-544"), true));

            AssertSourceDescriptions(
                CreateChainedConfiguration(instance),
                $"appsettings.{instance}.json",
                $"appsettings.{instance}.json",
                lookup.Object);
            AssertSourceDescriptions(
                CreateChainedConfiguration(instance, "--kerberoslocalgroup:File Group"),
                "startup argument --kerberoslocalgroup",
                $"appsettings.{instance}.json",
                lookup.Object);
            AssertSourceDescriptions(
                CreateChainedConfiguration(instance, "--kerberoslocalgroupsid:S-1-1-0"),
                $"appsettings.{instance}.json",
                "startup argument --kerberoslocalgroupsid",
                lookup.Object);
            AssertSourceDescriptions(
                CreateChainedConfiguration(instance, "--kerberoslocalgroup:File Group", "--kerberoslocalgroupsid:S-1-1-0"),
                "startup argument --kerberoslocalgroup",
                "startup argument --kerberoslocalgroupsid",
                lookup.Object);

            var higherPriorityConfiguration = new ConfigurationBuilder()
                .AddConfiguration(CreateChainedConfiguration(
                    instance,
                    "--kerberoslocalgroup:File Group",
                    "--kerberoslocalgroupsid:S-1-1-0"))
                .AddInMemoryCollection(new Dictionary<string, string>
                {
                    [ConfigurationConstants.KerberosLocalGroupNameKey] = "File Group",
                })
                .Build();
            AssertSourceDescriptions(
                higherPriorityConfiguration,
                "configuration",
                "startup argument --kerberoslocalgroupsid",
                lookup.Object);

            var invalidConfiguration = CreateChainedConfiguration(instance, "--kerberoslocalgroupsid:invalid");
            var invalid = ValidateConfiguration(invalidConfiguration, lookup.Object);
            Assert.Contains("SID from startup argument --kerberoslocalgroupsid is invalid", invalid, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            DeleteAppSettingsFile(path);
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

    private static IConfiguration CreateChainedConfiguration(string instance, params string[] arguments)
    {
        var configuration = CreateConfiguration(instance, arguments);
        return new ConfigurationBuilder()
            .AddConfiguration(new ConfigurationBuilder().AddConfiguration(configuration).Build())
            .Build();
    }

    private static IConfiguration CreateConfiguration(string instance, params string[] arguments)
    {
        var allArguments = new List<string> { $"--instance:{instance}" };
        allArguments.AddRange(arguments);
        var configuration = CommandLineArgumentHelper.CreateConfiguration(
            allArguments.ToArray(),
            out var error);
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
        string expectedNameSource,
        string expectedSidSource,
        Func<string, WindowsLocalGroupDetails> localGroupLookup)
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

    private static string WriteAppSettingsFile(string instance, string content)
    {
        var path = Path.Combine(AppContext.BaseDirectory, $"appsettings.{instance}.json");
        File.WriteAllText(path, content);
        return path;
    }

    private static void DeleteAppSettingsFile(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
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
