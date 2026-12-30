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
    private const string BindAddressKeyword = "--bindaddress:";
    private const string CorsAllowedOriginsKeyword = "--corsallowedorigins:";
    private const string SecurityCspKeyword = "--securitycsp:";
    private const string ApiAllowedHostsKeyword = "--apiallowedhosts:";
    private const string TestAppDataDirectory = "test/";
    private const string TestMachineName = "TestMachine";
    private const string TestBindAddress = "0.0.0.0";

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
        var argumentList = new List<string>();
        argumentList.Add($"{AppDataDirectoryKeyword}{dataDirectoryArgument}");
        argumentList.Add($"{PortKeyword}{portArgument}");
        argumentList.Add($"{DeviceNameKeyword}{machineNameArgument}");
        var config = CommandLineArgumentHelper.CreateConfiguration(argumentList.ToArray(), out var error);
        Assert.NotEmpty(error);
        Assert.Null(config);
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
            var appSettingsFileContent =
            "{" +
              "\"ApplicationSettings\": {" +
                 $"\"Port\": {portFromFile}," +
                 $"\"ApplicationDataDirectory\": \"{dataDirectoryFromFile}\"," +
                 "\"Https\": {" + 
                    $"\"Port\": {portFromFile}" + 
                 "}" +
              "}" +
            "}";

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

            var config = CommandLineArgumentHelper.CreateConfiguration(argumentList.ToArray(), out var error);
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
            if (File.Exists(appSettingsFilePath))
            {
                File.Delete(appSettingsFilePath);
            }
        }

    [Fact]
    internal void CreateConfiguration_SecurityOverrides_CliPrecedenceAndFileNotPersisted_Test()
    {
        var appSettingsFilePath = AppContext.BaseDirectory + "appsettings.json";
        try
        {
            var originalAppSettingsFileContent =
            "{" +
              "\"ApplicationSettings\": {" +
                 "\"ApplicationDataDirectory\": \"Adapters/Platform\"," +
                 "\"Https\": { \"Port\": 4567 }," +
                 "\"Cors\": { \"AllowedOrigins\": [\"https://json.example.com\"] }," +
                 "\"SecurityHeaders\": { \"ContentSecurityPolicy\": \"default-src 'self'\" }," +
                 "\"RequestOriginValidation\": { \"AllowedHosts\": [\"json-host\"] }" +
              "}" +
            "}";

            File.WriteAllText(appSettingsFilePath, originalAppSettingsFileContent);

            const string cliOrigins = "[\"https://cli.example.com\"]";
            const string cliCsp = "default-src 'none'; frame-ancestors 'none'";
            const string cliHosts = "[\"localhost\",\"127.0.0.1\"]";

            var arguments = new[]
            {
                $"{CorsAllowedOriginsKeyword}{cliOrigins}",
                $"{SecurityCspKeyword}{cliCsp}",
                $"{ApiAllowedHostsKeyword}{cliHosts}",
            };

            var config = CommandLineArgumentHelper.CreateConfiguration(arguments, out var error);

            Assert.Null(error);
            Assert.NotNull(config);
            Assert.Equal(cliOrigins, config.GetValue<string>(ConfigurationConstants.ApplicationCorsAllowedOriginsKey));
            Assert.Equal(cliCsp, config.GetValue<string>(ConfigurationConstants.ApplicationSecurityHeadersContentSecurityPolicyKey));
            Assert.Equal(cliHosts, config.GetValue<string>(ConfigurationConstants.ApplicationRequestOriginValidationAllowedHostsKey));

            Assert.Equal(originalAppSettingsFileContent, File.ReadAllText(appSettingsFilePath));
        }
        finally
        {
            if (File.Exists(appSettingsFilePath))
            {
                File.Delete(appSettingsFilePath);
            }
        }
    }
    }

    [Theory]
    [InlineData("--corsallowedorigins:not-json")]
    [InlineData("--apiallowedhosts:not-json")]
    internal void CreateConfiguration_InvalidJsonArrayOverrides_ReturnError(string argument)
    {
        var appSettingsFilePath = AppContext.BaseDirectory + "appsettings.json";
        try
        {
            var appSettingsFileContent =
            "{" +
              "\"ApplicationSettings\": {" +
                 "\"ApplicationDataDirectory\": \"Adapters/Platform\"," +
                 "\"Https\": { \"Port\": 4567 }" +
              "}" +
            "}";

            File.WriteAllText(appSettingsFilePath, appSettingsFileContent);

            var config = CommandLineArgumentHelper.CreateConfiguration(new[] { argument }, out var error);

            Assert.NotNull(error);
            Assert.Null(config);
        }
        finally
        {
            if (File.Exists(appSettingsFilePath))
            {
                File.Delete(appSettingsFilePath);
            }
        }
    }

    [Fact]
    internal void CreateConfiguration_CorsAllowedOriginsOverride_Test()
    {
        var appSettingsFilePath = AppContext.BaseDirectory + "appsettings.json";
        try
        {
            var appSettingsFileContent =
            "{" +
              "\"ApplicationSettings\": {" +
                 "\"ApplicationDataDirectory\": \"Adapters/Platform\"," +
                 "\"Https\": { \"Port\": 4567 }" +
              "}" +
            "}";

            File.WriteAllText(appSettingsFilePath, appSettingsFileContent);

            var arguments = new[] { $"{CorsAllowedOriginsKeyword}[\"https://ui.example.com\",\"https://ops.example.com\"]" };
            var config = CommandLineArgumentHelper.CreateConfiguration(arguments, out var error);

            Assert.Null(error);
            Assert.NotNull(config);
            Assert.Equal("[\"https://ui.example.com\",\"https://ops.example.com\"]", config.GetValue<string>(ConfigurationConstants.ApplicationCorsAllowedOriginsKey));
        }
        finally
        {
            if (File.Exists(appSettingsFilePath))
            {
                File.Delete(appSettingsFilePath);
            }
        }
    }

    [Fact]
    internal void CreateConfiguration_ApiAllowedHostsOverride_Test()
    {
        var appSettingsFilePath = AppContext.BaseDirectory + "appsettings.json";
        try
        {
            var appSettingsFileContent =
            "{" +
              "\"ApplicationSettings\": {" +
                 "\"ApplicationDataDirectory\": \"Adapters/Platform\"," +
                 "\"Https\": { \"Port\": 4567 }" +
              "}" +
            "}";

            File.WriteAllText(appSettingsFilePath, appSettingsFileContent);

            var arguments = new[] { $"{ApiAllowedHostsKeyword}[\"localhost\",\"127.0.0.1\"]" };
            var config = CommandLineArgumentHelper.CreateConfiguration(arguments, out var error);

            Assert.Null(error);
            Assert.NotNull(config);
            Assert.Equal("[\"localhost\",\"127.0.0.1\"]", config.GetValue<string>(ConfigurationConstants.ApplicationRequestOriginValidationAllowedHostsKey));
        }
        finally
        {
            if (File.Exists(appSettingsFilePath))
            {
                File.Delete(appSettingsFilePath);
            }
        }
    }

    [Fact]
    internal void CreateConfiguration_SecurityCspOverride_Test()
    {
        var appSettingsFilePath = AppContext.BaseDirectory + "appsettings.json";
        try
        {
            var appSettingsFileContent =
            "{" +
              "\"ApplicationSettings\": {" +
                 "\"ApplicationDataDirectory\": \"Adapters/Platform\"," +
                 "\"Https\": { \"Port\": 4567 }" +
              "}" +
            "}";

            File.WriteAllText(appSettingsFilePath, appSettingsFileContent);

            const string csp = "default-src 'none'; frame-ancestors 'none'";
            var arguments = new[] { $"{SecurityCspKeyword}{csp}" };
            var config = CommandLineArgumentHelper.CreateConfiguration(arguments, out var error);

            Assert.Null(error);
            Assert.NotNull(config);
            Assert.Equal(csp, config.GetValue<string>(ConfigurationConstants.ApplicationSecurityHeadersContentSecurityPolicyKey));
        }
        finally
        {
            if (File.Exists(appSettingsFilePath))
            {
                File.Delete(appSettingsFilePath);
            }
        }
    }

    [Fact]
    internal void CreateConfiguration_InvalidBindAddressArgument_IsPreservedForCentralValidation_Test()
    {
        var appSettingsFilePath = AppContext.BaseDirectory + "appsettings.json";
        try
        {
            var appSettingsFileContent =
            "{" +
              "\"ApplicationSettings\": {" +
                 "\"Port\": 4567," +
                 "\"ApplicationDataDirectory\": \"Adapters/Platform\"" +
              "}" +
            "}";

            File.WriteAllText(appSettingsFilePath, appSettingsFileContent);

            var argumentList = new List<string>
            {
                $"{BindAddressKeyword}invalid-address",
            };

            var config = CommandLineArgumentHelper.CreateConfiguration(argumentList.ToArray(), out var error);

            Assert.Null(error);
            Assert.NotNull(config);
            Assert.Equal("invalid-address", config.GetValue<string>(ConfigurationConstants.ApplicationBindAddressKey));
        }
        finally
        {
            if (File.Exists(appSettingsFilePath))
            {
                File.Delete(appSettingsFilePath);
            }
        }
    }

    [Fact]
    internal void CreateConfiguration_ValidBindAddressArgument_Test()
    {
        var appSettingsFilePath = AppContext.BaseDirectory + "appsettings.json";
        try
        {
            var appSettingsFileContent =
            "{" +
              "\"ApplicationSettings\": {" +
                 "\"Port\": 4567," +
                 "\"ApplicationDataDirectory\": \"Adapters/Platform\"" +
              "}" +
            "}";

            File.WriteAllText(appSettingsFilePath, appSettingsFileContent);

            var argumentList = new List<string>
            {
                $"{BindAddressKeyword}{TestBindAddress}",
            };

            var config = CommandLineArgumentHelper.CreateConfiguration(argumentList.ToArray(), out var error);

            Assert.Null(error);
            Assert.NotNull(config);
            Assert.Equal(TestBindAddress, config.GetValue<string>(ConfigurationConstants.ApplicationBindAddressKey));
        }
        finally
        {
            if (File.Exists(appSettingsFilePath))
            {
                File.Delete(appSettingsFilePath);
            }
        }
    }

    [Fact]
    internal void CreateConfiguration_BindAddressFromJson_UsedWhenCliMissing_Test()
    {
        var appSettingsFilePath = AppContext.BaseDirectory + "appsettings.json";
        try
        {
            var appSettingsFileContent =
            "{" +
              "\"ApplicationSettings\": {" +
                 "\"ApplicationDataDirectory\": \"Adapters/Platform\"," +
                 "\"BindAddress\": \"10.20.30.40\"," +
                 "\"Https\": { \"Port\": 4567 }" +
              "}" +
            "}";

            File.WriteAllText(appSettingsFilePath, appSettingsFileContent);

            var config = CommandLineArgumentHelper.CreateConfiguration(Array.Empty<string>(), out var error);

            Assert.Null(error);
            Assert.NotNull(config);
            Assert.Equal("10.20.30.40", config.GetValue<string>(ConfigurationConstants.ApplicationBindAddressKey));
        }
        finally
        {
            if (File.Exists(appSettingsFilePath))
            {
                File.Delete(appSettingsFilePath);
            }
        }
    }

    [Fact]
    internal void CreateConfiguration_BindAddressCliOverridesJson_Test()
    {
        var appSettingsFilePath = AppContext.BaseDirectory + "appsettings.json";
        try
        {
            var appSettingsFileContent =
            "{" +
              "\"ApplicationSettings\": {" +
                 "\"ApplicationDataDirectory\": \"Adapters/Platform\"," +
                 "\"BindAddress\": \"10.20.30.40\"," +
                 "\"Https\": { \"Port\": 4567 }" +
              "}" +
            "}";

            File.WriteAllText(appSettingsFilePath, appSettingsFileContent);

            var arguments = new[] { $"{BindAddressKeyword}127.0.0.1" };
            var config = CommandLineArgumentHelper.CreateConfiguration(arguments, out var error);

            Assert.Null(error);
            Assert.NotNull(config);
            Assert.Equal("127.0.0.1", config.GetValue<string>(ConfigurationConstants.ApplicationBindAddressKey));
        }
        finally
        {
            if (File.Exists(appSettingsFilePath))
            {
                File.Delete(appSettingsFilePath);
            }
        }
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
}
