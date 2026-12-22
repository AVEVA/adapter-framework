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
using System.Runtime.Versioning;
using System.Security.Principal;
using AdapterFramework.Data.Framework.Host.Authentication;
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
                ? "configured SID is invalid"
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
        Assert.Contains("SID does not match", result.FailureMessage, StringComparison.OrdinalIgnoreCase);
    }

    [WindowsFact]
    [SupportedOSPlatform("windows")]
    public void Validate_ArgumentOverrides_ValidatesEffectiveNameAndSid()
    {
        var instance = Guid.NewGuid().ToString("N");
        var path = Path.Combine(AppContext.BaseDirectory, $"appsettings.{instance}.json");
        try
        {
            File.WriteAllText(path, "{\"ApplicationSettings\":{\"Authorization\":{\"AccessAdapter\":{\"Kerberos\":{" +
                "\"LocalGroup\":{\"Name\":\"File Group\",\"Sid\":\"S-1-1-0\"}}}}}}");
            var configuration = CommandLineArgumentHelper.CreateConfiguration(new[]
            {
                $"--instance:{instance}",
                "--kerberoslocalgroup:Override Group",
                "--kerberoslocalgroupsid:S-1-5-32-544",
            }, out var error);
            Assert.Null(error);

            var options = new AccessAdapterAuthorizationOptions();
            configuration.GetSection(AccessAdapterAuthorizationOptions.SectionName).Bind(options);
            var lookup = new Mock<Func<string, WindowsLocalGroupDetails>>();
            lookup.Setup(x => x("Override Group"))
                .Returns(new WindowsLocalGroupDetails(new SecurityIdentifier("S-1-5-32-544"), true));
            Assert.True(Validate(options, lookup.Object).Succeeded);

            lookup.Setup(x => x("Override Group"))
                .Returns(new WindowsLocalGroupDetails(new SecurityIdentifier("S-1-1-0"), true));
            Assert.Contains("SID does not match", Validate(options, lookup.Object).FailureMessage, StringComparison.OrdinalIgnoreCase);

            var invalidConfiguration = CommandLineArgumentHelper.CreateConfiguration(new[]
            {
                $"--instance:{instance}",
                "--kerberoslocalgroup:Override Group",
                "--kerberoslocalgroupsid:invalid",
            }, out error);
            Assert.Null(error);
            var invalidOptions = new AccessAdapterAuthorizationOptions();
            invalidConfiguration.GetSection(AccessAdapterAuthorizationOptions.SectionName).Bind(invalidOptions);
            Assert.Contains("configured SID is invalid", Validate(invalidOptions, lookup.Object).FailureMessage, StringComparison.OrdinalIgnoreCase);

            var missingConfiguration = CommandLineArgumentHelper.CreateConfiguration(new[]
            {
                $"--instance:{instance}",
                "--kerberoslocalgroup:Missing Group",
            }, out error);
            Assert.Null(error);
            var missingOptions = new AccessAdapterAuthorizationOptions();
            missingConfiguration.GetSection(AccessAdapterAuthorizationOptions.SectionName).Bind(missingOptions);
            Assert.Contains("does not exist", Validate(missingOptions, lookup.Object).FailureMessage, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static ValidateOptionsResult Validate(
        AccessAdapterAuthorizationOptions options,
        Func<string, WindowsLocalGroupDetails> localGroupLookup = null)
    {
        IValidateOptions<AccessAdapterAuthorizationOptions> validator =
            localGroupLookup == null
                ? new KerberosOptionsStartupValidator(
                    NullLogger.Instance,
                    new ConfigurationBuilder().Build())
                : new KerberosOptionsStartupValidator(
                    NullLogger.Instance,
                    new ConfigurationBuilder().Build(),
                    localGroupLookup: localGroupLookup);

        return validator.Validate(Options.DefaultName, options);
    }
}
