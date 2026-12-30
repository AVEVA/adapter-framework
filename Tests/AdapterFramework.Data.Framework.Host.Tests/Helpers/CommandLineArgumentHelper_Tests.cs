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
using Microsoft.Extensions.Configuration;
using AdapterFramework.Data.Framework.Host.Configuration;
using AdapterFramework.Data.Framework.Host.Helpers;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]
namespace AdapterFramework.Data.Framework.Host.Tests.Helpers;

public class CommandLineArgumentHelper_Tests : IDisposable
{
    private const string AppDataDirectoryKeyword = "--appLicationdatadirectory:";
    private const string PortKeyword = "--port:";
    private const string DeviceNameKeyword = "--deviceName:";
    private const string KerberosLocalGroupArgument = "--kerberoslocalgroup";
    private const string KerberosLocalGroupSidArgument = "--kerberoslocalgroupsid";
    private const string UppercaseKerberosLocalGroupSidArgument = "--KERBEROSLOCALGROUPSID";
    private const string KerberosLocalGroupParameter = $"{KerberosLocalGroupArgument}:";
    private const string KerberosLocalGroupSidParameter = $"{KerberosLocalGroupSidArgument}:";
    private const string FileGroupName = "File Group";
    private const string FileGroupSid = "S-1-5-21-1";
    private const string KerberosAuthorizationContent =
        "\"Authorization\":{\"AccessAdapter\":{\"Kerberos\":{" +
        "\"LocalGroup\":{\"Name\":\"" + FileGroupName + "\",\"Sid\":\"" + FileGroupSid + "\"}}}}";
    private const string KerberosModeContent = "\"Authentication\":{\"Mode\":\"Kerberos\"}";
    private const string KerberosAppSettingsContent =
        "{\"ApplicationSettings\":{" + KerberosModeContent + "," + KerberosAuthorizationContent + "}}";
    private const string TestAppDataDirectory = "test/";
    private const string TestMachineName = "TestMachine";

    private readonly TextWriter _defaultTextWriter;
    private bool _disposed;

    public CommandLineArgumentHelper_Tests()
    {
        _defaultTextWriter = Console.Out;
    }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    [Theory]
    [InlineData("", "", "")]
    [InlineData("", "1234", TestMachineName)]
    [InlineData(TestAppDataDirectory, "", TestMachineName)]
    [InlineData(TestAppDataDirectory, "abcd", TestMachineName)]
    [InlineData(TestAppDataDirectory, "0", TestMachineName)]
    [InlineData(TestAppDataDirectory, "65535", TestMachineName)]
    [InlineData(TestAppDataDirectory, "65535", "")]
    [InlineData(TestAppDataDirectory, "65535", "  ")]
    internal void CreateConfiguration_InvalidArguments_Test(string dataDirectoryArgument, string portArgument, string machineNameArgument)
    {
        var appSettingsFilePath = AppContext.BaseDirectory + "appsettings.json";
        try
        {
            var portFromFile = "4567";
            var dataDirectoryFromFile = "Adapters/Platform";
            var appSettingsFileContent = CreateAppSettingsContent(portFromFile, dataDirectoryFromFile);

            File.WriteAllText(appSettingsFilePath, appSettingsFileContent);

            var argumentList = new List<string>();
            argumentList.Add($"{AppDataDirectoryKeyword}{dataDirectoryArgument}");
            argumentList.Add($"{PortKeyword}{portArgument}");
            argumentList.Add($"{DeviceNameKeyword}{machineNameArgument}");
            var config = CommandLineArgumentHelper.CreateConfiguration([.. argumentList], out var error, out var _, out var _, out var _);
            Assert.NotEmpty(error);
            Assert.Null(config);
        }
        finally
        {
            DeleteAppSettingsFile(appSettingsFilePath);
        }
    }

    [Theory]
    [InlineData(TestAppDataDirectory, "1234", TestMachineName)]
    [InlineData(null, "1234", null)]
    [InlineData(TestAppDataDirectory, null, null)]
    [InlineData(null, null, null)]
    [InlineData(null, null, TestMachineName)]
    internal void CreateConfiguration_ValidArguments_Test(string dataDirectoryArgument, string portArgument, string machineNameArgument)
    {
        var appSettingsFilePath = AppContext.BaseDirectory + "appsettings.json";
        try
        {
            var portFromFile = "4567";
            var dataDirectoryFromFile = "Adapters/Platform";
            var appSettingsFileContent = CreateAppSettingsContent(portFromFile, dataDirectoryFromFile);

            File.WriteAllText(appSettingsFilePath, appSettingsFileContent);

            var argumentList = new List<string>();
            if (dataDirectoryArgument != null)
            {
                argumentList.Add($"{AppDataDirectoryKeyword.ToUpperInvariant()}{dataDirectoryArgument}");
            }

            if (portArgument != null)
            {
                argumentList.Add($"{PortKeyword}{portArgument}");
            }

            if (machineNameArgument != null)
            {
                argumentList.Add($"{DeviceNameKeyword.ToUpperInvariant()}{machineNameArgument}");
            }

            var config = CommandLineArgumentHelper.CreateConfiguration([.. argumentList], out var error, out var _, out var _, out var _);
            Assert.Null(error);
            Assert.NotNull(config);

            if (dataDirectoryArgument != null)
            {
                Assert.Equal(dataDirectoryArgument, config.GetValue<string>(ConfigurationConstants.ApplicationDataDirectoryKey));
            }
            else
            {
                Assert.Equal(dataDirectoryFromFile, config.GetValue<string>(ConfigurationConstants.ApplicationDataDirectoryKey));
            }

            if (portArgument != null)
            {
                Assert.Equal(portArgument, config.GetValue<string>(ConfigurationConstants.ApplicationPortKey));
            }
            else
            {
                Assert.Equal(portFromFile, config.GetValue<string>(ConfigurationConstants.ApplicationPortKey));
            }

            Assert.Equal(machineNameArgument, config.GetValue<string>(ConfigurationConstants.DeviceNameKey));
        }
        finally
        {
            DeleteAppSettingsFile(appSettingsFilePath);
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    internal void CreateConfiguration_KerberosArguments_OverrideSettings(bool overrideName, bool overrideSid)
    {
        var appSettingsFilePath = AppContext.BaseDirectory + "appsettings.json";
        const string overriddenName = "AVEVA Adapter API Users - INSTANCE";
        const string overriddenSid = "S-1-5-21-123";
        try
        {
            File.WriteAllText(appSettingsFilePath, KerberosAppSettingsContent);

            var arguments = new List<string>();
            if (overrideName)
            {
                arguments.Add($"{KerberosLocalGroupParameter}{overriddenName}");
            }
            if (overrideSid)
            {
                arguments.Add($"{KerberosLocalGroupSidParameter}{overriddenSid}");
            }

            var configuration = CommandLineArgumentHelper.CreateConfiguration([.. arguments], out var error);

            Assert.Null(error);
            Assert.Equal(overrideName ? overriddenName : FileGroupName, configuration[ConfigurationConstants.KerberosLocalGroupNameKey]);
            Assert.Equal(overrideSid ? overriddenSid : FileGroupSid, configuration[ConfigurationConstants.KerberosLocalGroupSidKey]);
            Assert.Equal(KerberosAppSettingsContent, File.ReadAllText(appSettingsFilePath));
        }
        finally
        {
            DeleteAppSettingsFile(appSettingsFilePath);
        }
    }

    [Theory]
    [InlineData(KerberosLocalGroupParameter, KerberosLocalGroupParameter)]
    [InlineData(KerberosLocalGroupParameter + "   ", KerberosLocalGroupParameter)]
    [InlineData(KerberosLocalGroupSidParameter, KerberosLocalGroupSidParameter)]
    [InlineData(KerberosLocalGroupSidParameter + "  ", KerberosLocalGroupSidParameter)]
    [InlineData(KerberosLocalGroupArgument, KerberosLocalGroupParameter)]
    [InlineData(UppercaseKerberosLocalGroupSidArgument, KerberosLocalGroupSidParameter)]
    internal void CreateConfiguration_EmptyKerberosArgument_ReturnsError(string argument, string expectedArgument)
    {
        var appSettingsFilePath = AppContext.BaseDirectory + "appsettings.json";
        try
        {
            File.WriteAllText(appSettingsFilePath, "{\"ApplicationSettings\":{}}");
            var configuration = CommandLineArgumentHelper.CreateConfiguration(new[] { argument }, out var error);
            Assert.Null(configuration);
            Assert.Contains(expectedArgument, error, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            DeleteAppSettingsFile(appSettingsFilePath);
        }
    }

    [Theory]
    [InlineData("prefix" + KerberosLocalGroupParameter + "Unexpected")]
    [InlineData("prefix" + KerberosLocalGroupSidParameter + "S-1-5-21-123")]
    internal void CreateConfiguration_KerberosArgumentNotAtStart_IsIgnored(string argument)
    {
        var appSettingsFilePath = AppContext.BaseDirectory + "appsettings.json";
        try
        {
            File.WriteAllText(appSettingsFilePath, KerberosAppSettingsContent);

            var configuration = CommandLineArgumentHelper.CreateConfiguration([argument], out var error);

            Assert.Null(error);
            Assert.Equal(FileGroupName, configuration[ConfigurationConstants.KerberosLocalGroupNameKey]);
            Assert.Equal(FileGroupSid, configuration[ConfigurationConstants.KerberosLocalGroupSidKey]);
        }
        finally
        {
            DeleteAppSettingsFile(appSettingsFilePath);
        }
    }

    [Fact]
    internal void CreateConfiguration_RepeatedKerberosArgument_LastValueWins()
    {
        var appSettingsFilePath = AppContext.BaseDirectory + "appsettings.json";
        try
        {
            File.WriteAllText(appSettingsFilePath, "{\"ApplicationSettings\":{" + KerberosModeContent + "}}");
            var configuration = CommandLineArgumentHelper.CreateConfiguration(
                 [$"{KerberosLocalGroupParameter}first", $"{KerberosLocalGroupParameter}last"],
                out var error);
            Assert.Null(error);
            Assert.Equal("last", configuration[ConfigurationConstants.KerberosLocalGroupNameKey]);
        }
        finally
        {
            DeleteAppSettingsFile(appSettingsFilePath);
        }
    }

    [Theory]
    [InlineData("--authmode")]
    [InlineData("--authmode=Kerberos")]
    [InlineData("--authmode:  ")]
    [InlineData("--authmode:Unknown")]
    [InlineData("--authmode:0")]
    [InlineData("--authmode:Kerberos, None")]
    public void Parse_InvalidAuthModeArgument_ReturnsError(string argument)
    {
        var overrides = new Dictionary<string, string>();

        Assert.False(StartupArgumentsParser.Parse([argument], overrides, out var error, out _, out _));
        Assert.Contains("--authmode", error, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(ConfigurationConstants.AuthModeKey, overrides.Keys);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("Kerberos", "Kerberos", "--kerberoslocalgroup:Override")]
    [InlineData("Kerberos", "None", "--AUTHMODE: none ")]
    [InlineData("None", "Kerberos", "--kerberoslocalgroup:Override", "--authmode:kerberos")]
    [InlineData("Kerberos", "Kerberos", "--authmode:None", "--authmode:Kerberos", "--kerberoslocalgroupsid:S-1-5-21-123")]
    internal void CreateConfiguration_CompatibleAuthMode_UsesEffectiveMode(string fileMode, string expectedMode, params string[] arguments)
    {
        var configuration = CreateAuthConfiguration(fileMode, arguments, out var error);

        Assert.Null(error);
        Assert.Equal(expectedMode, configuration[ConfigurationConstants.AuthModeKey]);
    }

    [Theory]
    [InlineData("Kerberos", "--kerberoslocalgroup", "--authmode:None", "--kerberoslocalgroup:Override")]
    [InlineData("Kerberos", "--kerberoslocalgroupsid", "--kerberoslocalgroupsid:S-1-5-21-123", "--authmode:None")]
    [InlineData(null, "--kerberoslocalgroup", "--kerberoslocalgroup:Override")]
    [InlineData("None", "--kerberoslocalgroupsid", "--kerberoslocalgroupsid:S-1-5-21-123")]
    internal void CreateConfiguration_KerberosArgumentWithOtherAuthMode_ReturnsError(string fileMode, string expectedArgument, params string[] arguments)
    {
        var configuration = CreateAuthConfiguration(fileMode, arguments, out var error);

        Assert.Null(configuration);
        Assert.Contains($"{expectedArgument}", error, StringComparison.Ordinal);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (_disposed)
        {
            return;
        }

        if (disposing)
        {
            Console.SetOut(_defaultTextWriter);
        }

        _disposed = true;
    }

    private static void DeleteAppSettingsFile(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    private static IConfiguration CreateAuthConfiguration(string fileMode, string[] arguments, out string error)
    {
        var appSettingsFilePath = AppContext.BaseDirectory + "appsettings.json";
        var authentication = fileMode == null ? string.Empty : $"\"Authentication\":{{\"Mode\":\"{fileMode}\"}},";
        try
        {
            File.WriteAllText(appSettingsFilePath, $"{{\"ApplicationSettings\":{{{authentication}{KerberosAuthorizationContent}}}}}");
            return CommandLineArgumentHelper.CreateConfiguration(arguments, out error);
        }
        finally
        {
            DeleteAppSettingsFile(appSettingsFilePath);
        }
    }

    private static string CreateAppSettingsContent(string port, string dataDirectory)
    {
        return "{" +
              "\"ApplicationSettings\": {" +
                 $"\"Port\": {port}," +
                 $"\"ApplicationDataDirectory\": \"{dataDirectory}\"," +
                 "\"Https\": {" +
                    $"\"Port\": {port}" +
                 "}" +
              "}" +
            "}";
    }
}
