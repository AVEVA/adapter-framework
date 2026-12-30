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
using System.Security.Cryptography.X509Certificates;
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
    private readonly string _instanceId = Guid.NewGuid().ToString("N");
    private bool _disposed;

    private string AppSettingsFilePath => Path.Combine(AppContext.BaseDirectory, $"appsettings.{_instanceId}.json");

    private IConfiguration CreateInstanceConfiguration(string[] arguments, out string error) =>
        CommandLineArgumentHelper.CreateConfiguration([$"--instance:{_instanceId}", .. arguments], out error);

    private IConfiguration CreateInstanceConfiguration(string[] arguments, out string error, out string warning, out string dataDirectory, out bool certificateSelectionOverridden) =>
        CommandLineArgumentHelper.CreateConfiguration([$"--instance:{_instanceId}", .. arguments], out error, out warning, out dataDirectory, out certificateSelectionOverridden);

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
        var appSettingsFilePath = AppSettingsFilePath;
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
            var config = CreateInstanceConfiguration([.. argumentList], out var error);
            Assert.NotEmpty(error);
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

    [Theory]
    // Thumbprint supplied together with cert path and key path
    [InlineData("--httpscertthumbprint:ABCDEF1234567890ABCDEF1234567890ABCDEF12", "--httpscertpath:/tmp/cert.pem", "--httpscertkeypath:/tmp/key.pem", null, null)]
    // Thumbprint supplied together with cert path
    [InlineData("--httpscertthumbprint:ABCDEF1234567890ABCDEF1234567890ABCDEF12", "--httpscertpath:/tmp/cert.pem", null, null, null)]
    // Thumbprint supplied together with key path
    [InlineData("--httpscertthumbprint:ABCDEF1234567890ABCDEF1234567890ABCDEF12", null, "--httpscertkeypath:/tmp/key.pem", null, null)]
    // Thumbprint with invalid store location
    [InlineData("--httpscertthumbprint:ABCDEF1234567890ABCDEF1234567890ABCDEF12", null, null, "--httpscertstorelocation:InvalidStoreLocation", null)]
    // Thumbprint with empty store location
    [InlineData("--httpscertthumbprint:ABCDEF1234567890ABCDEF1234567890ABCDEF12", null, null, "--httpscertstorelocation:", null)]
    // Thumbprint with invalid store name
    [InlineData("--httpscertthumbprint:ABCDEF1234567890ABCDEF1234567890ABCDEF12", null, null, null, "--httpscertstorename:InvalidStoreName")]
    // Thumbprint with empty store name
    [InlineData("--httpscertthumbprint:ABCDEF1234567890ABCDEF1234567890ABCDEF12", null, null, null, "--httpscertstorename:")]
    // Thumbprint with invalid validation mode
    [InlineData("--httpscertthumbprint:ABCDEF1234567890ABCDEF1234567890ABCDEF12", null, null, null, null, "--httpscertvalidationmode:InvalidValidationMode")]
    // Thumbprint with empty validation mode
    [InlineData("--httpscertthumbprint:ABCDEF1234567890ABCDEF1234567890ABCDEF12", null, null, null, null, "--httpscertvalidationmode:")]
    // Thumbprint too short
    [InlineData("--httpscertthumbprint:ABCDEF", null, null, null, null)]
    // Thumbprint too long
    [InlineData("--httpscertthumbprint:ABCDEF1234567890ABCDEF1234567890ABCDEF12AAAA", null, null, null, null)]
    // Thumbprint empty value
    [InlineData("--httpscertthumbprint:", null, null, null, null)]
    // Thumbprint argument name missing ending colon
    [InlineData("--httpscertthumbprint", null, null, null, null)]
    // Cert path without key path
    [InlineData(null, "--httpscertpath:/tmp/cert.pem", null, null, null)]
    // Key path without cert path
    [InlineData(null, null, "--httpscertkeypath:/tmp/key.pem", null, null)]
    // Cert path empty value
    [InlineData(null, "--httpscertpath:", "--httpscertkeypath:/tmp/key.pem", null, null)]
    // Key path empty value
    [InlineData(null, "--httpscertpath:/tmp/cert.pem", "--httpscertkeypath:", null, null)]
    internal void CreateConfiguration_InvalidServerCertificateArguments_Test(
        string thumbprintArgument,
        string certPathArgument,
        string certKeyPathArgument,
        string storeLocationArgument,
        string storeNameArgument,
        string validationModeArgument = null)
    {
        var appSettingsFilePath = AppSettingsFilePath;
        try
        {
            var portFromFile = "4567";
            var dataDirectoryFromFile = "Adapters/Platform";
            var appSettingsFileContent = CreateAppSettingsContent(portFromFile, dataDirectoryFromFile);

            File.WriteAllText(appSettingsFilePath, appSettingsFileContent);

            var argumentList = new List<string>();

            if (thumbprintArgument is not null)
            {
                argumentList.Add(thumbprintArgument);
            }

            if (storeLocationArgument is not null)
            {
                argumentList.Add(storeLocationArgument);
            }

            if (storeNameArgument is not null)
            {
                argumentList.Add(storeNameArgument);
            }

            if (certKeyPathArgument is not null)
            {
                argumentList.Add(certKeyPathArgument);
            }

            if (certPathArgument is not null)
            {
                argumentList.Add(certPathArgument);
            }

            if (validationModeArgument is not null)
            {
                argumentList.Add(validationModeArgument);
            }

            var config = CreateInstanceConfiguration([.. argumentList], out var error);
            Assert.NotEmpty(error);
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

    [Theory]
    [InlineData("--httpshstsenabled:t", null, null, null)]
    [InlineData("--httpshstsenabled:", null, null, null)]
    [InlineData(null, "--httpshstsmaxagedays:1d", null, null)]
    [InlineData(null, "--httpshstsmaxagedays:", null, null)]
    [InlineData(null, null, "--httpshstsincludesubdomains:T", null)]
    [InlineData(null, null, "--httpshstsincludesubdomains:", null)]
    [InlineData(null, null, null, "--httpshstspreload:t")]
    [InlineData(null, null, null, "--httpshstspreload:")]
    internal void CreateConfiguration_InvalidHstsArguments_Test(
        string hstsEnabledArgument, 
        string hstsMaxAgeDaysArgument, 
        string hstsIncludeSubdomainsArgument, 
        string hstsPreloadArgument)
    {
        var appSettingsFilePath = AppSettingsFilePath;
        try
        {
            var portFromFile = "4567";
            var dataDirectoryFromFile = "Adapters/Platform";
            var appSettingsFileContent = CreateAppSettingsContent(portFromFile, dataDirectoryFromFile);

            File.WriteAllText(appSettingsFilePath, appSettingsFileContent);

            var argumentList = new List<string>();

            if (hstsEnabledArgument != null)
            {
                argumentList.Add(hstsEnabledArgument);
            }

            if (hstsMaxAgeDaysArgument != null)
            {
                argumentList.Add(hstsMaxAgeDaysArgument);
            }

            if (hstsIncludeSubdomainsArgument != null)
            {
                argumentList.Add(hstsIncludeSubdomainsArgument);
            }

            if (hstsPreloadArgument != null)
            {
                argumentList.Add(hstsPreloadArgument);
            }

            var config = CreateInstanceConfiguration([.. argumentList], out var error);
            Assert.NotEmpty(error);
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

    [Theory]
    [InlineData(true)]   // invalid cert argument BEFORE --applicationdatadirectory:
    [InlineData(false)]  // invalid cert argument AFTER  --applicationdatadirectory:
    public void CreateConfiguration_InvalidArgument_OrderRelativeToApplicationDataDirectory_ProducesSameFailure(bool invalidArgumentFirst)
    {
        var instanceId = Guid.NewGuid().ToString("N");
        var appSettingsPath = Path.Combine(AppContext.BaseDirectory, $"appsettings.{instanceId}.json");
        var dataDirectory = Path.Combine(Path.GetTempPath(), instanceId);
        Directory.CreateDirectory(dataDirectory);

        var appSettingsJson = """
        {
          "ApplicationSettings": {
            "ApplicationDataDirectory": "Adapters/Platform",
            "Port": 4567,
            "Https": {
              "Port": 4567,
              "ServerCertificate": {
                "SelectionMode": "Store",
                "Thumbprint": "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA",
                "ValidationMode": "AllowExpiredAndRevoked"
              }
            }
          }
        }
        """;

        try
        {
            File.WriteAllText(appSettingsPath, appSettingsJson);

            var invalidCertificateArgument = $"--httpscertthumbprint:ABCDEF";
            var applicationDataDirectoryArgument = $"--applicationdatadirectory:{dataDirectory}";

            var args = invalidArgumentFirst
                ? new[]
                    {
                    $"--instance:{instanceId}",
                    invalidCertificateArgument,
                    applicationDataDirectoryArgument,
                    }
                : new[]
                    {
                    $"--instance:{instanceId}",
                    applicationDataDirectoryArgument,
                    invalidCertificateArgument,
                    };

            var configuration = CommandLineArgumentHelper.CreateConfiguration(
                args,
                out var errorMessage,
                out var warningMessage,
                out var resolvedApplicationDataDir,
                out var commandLineOverridesSelectionMode);

            
            // In both orders, the application data directory is resolved from the command line argument, not from the appsettings.json.
            Assert.Null(configuration);
            Assert.False(string.IsNullOrWhiteSpace(errorMessage));
            Assert.Equal(dataDirectory, resolvedApplicationDataDir);
            Assert.False(commandLineOverridesSelectionMode);
        }
        finally
        {
            if (File.Exists(appSettingsPath))
            {
                File.Delete(appSettingsPath);
            }

            if (Directory.Exists(dataDirectory))
            {
                Directory.Delete(dataDirectory, recursive: true);
            }
        }
    }

    [Theory]
    [InlineData("--httpscertstorelocation:CurrentUser", "--httpscertstorename:My")]
    [InlineData("--httpscertstorelocation:currentUser", null)]
    [InlineData(null, "--httpscertstorename:my")]
    public void CreateConfiguration_StoreLocationOrStoreNameWithoutThumbprint_Warning(string storeLocation, string storeName)
    {
        var appSettingsFilePath = AppSettingsFilePath;
        try
        {
            var portFromFile = "4567";
            var dataDirectoryFromFile = "Adapters/Platform";
            var appSettingsFileContent = CreateAppSettingsContent(portFromFile, dataDirectoryFromFile);

            File.WriteAllText(appSettingsFilePath, appSettingsFileContent);

            var argumentList = new List<string>();
            if (storeLocation != null)
            {
                argumentList.Add(storeLocation);
            }

            if (storeName != null)
            {
                argumentList.Add(storeName);
            }

            var config = CreateInstanceConfiguration([.. argumentList], out var error, out var warning, out _, out _);
            using var configurationLifetime = config as IDisposable;
            Assert.Null(error);
            Assert.NotNull(warning);
            Assert.NotNull(config);
        }
        finally
        {
            if (File.Exists(appSettingsFilePath))
            {
                File.Delete(appSettingsFilePath);
            }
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
        var appSettingsFilePath = AppSettingsFilePath;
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

            var config = CreateInstanceConfiguration([.. argumentList], out var error);
            using var configurationLifetime = config as IDisposable;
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

    }

    [Fact]
    internal void CreateConfiguration_SecurityOverrides_CliPrecedenceAndFileNotPersisted_Test()
    {
        var appSettingsFilePath = AppSettingsFilePath;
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

            var config = CreateInstanceConfiguration(arguments, out var error);
            using var configurationLifetime = config as IDisposable;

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

    [Theory]
    [InlineData("--corsallowedorigins:not-json")]
    [InlineData("--apiallowedhosts:not-json")]
    internal void CreateConfiguration_InvalidJsonArrayOverrides_ReturnError(string argument)
    {
        var appSettingsFilePath = AppSettingsFilePath;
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

            var config = CreateInstanceConfiguration([argument], out var error);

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
        var appSettingsFilePath = AppSettingsFilePath;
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
            var config = CreateInstanceConfiguration(arguments, out var error);
            using var configurationLifetime = config as IDisposable;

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
        var appSettingsFilePath = AppSettingsFilePath;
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
            var config = CreateInstanceConfiguration(arguments, out var error);
            using var configurationLifetime = config as IDisposable;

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
        var appSettingsFilePath = AppSettingsFilePath;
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
            var config = CreateInstanceConfiguration(arguments, out var error);
            using var configurationLifetime = config as IDisposable;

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
        var appSettingsFilePath = AppSettingsFilePath;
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

            var config = CreateInstanceConfiguration([.. argumentList], out var error);
            using var configurationLifetime = config as IDisposable;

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
        var appSettingsFilePath = AppSettingsFilePath;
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

            var config = CreateInstanceConfiguration([.. argumentList], out var error);
            using var configurationLifetime = config as IDisposable;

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
        var appSettingsFilePath = AppSettingsFilePath;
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

            var config = CreateInstanceConfiguration([], out var error);
            using var configurationLifetime = config as IDisposable;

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
        var appSettingsFilePath = AppSettingsFilePath;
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
            var config = CreateInstanceConfiguration(arguments, out var error);
            using var configurationLifetime = config as IDisposable;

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

    [Theory]
    // Thumbprint only
    [InlineData("--httpscertthumbprint:ABCDEF1234567890ABCDEF1234567890ABCDEF12", null, null, null, null)]
    // Thumbprint with explicit validation mode
    [InlineData("--httpscertthumbprint:ABCDEF1234567890ABCDEF1234567890ABCDEF12", null, null, null, null, "--httpscertvalidationmode:Strict")]
    // Thumbprint with explicit store location
    [InlineData("--httpscertthumbprint:ABCDEF1234567890ABCDEF1234567890ABCDEF12", null, null, "--httpscertstorelocation:CurrentUser", null)]
    // Thumbprint with explicit store name
    [InlineData("--httpscertthumbprint:ABCDEF1234567890ABCDEF1234567890ABCDEF12", null, null, null, "--httpscertstorename:Root")]
    // Thumbprint with both store location and store name
    [InlineData("--httpscertthumbprint:ABCDEF1234567890ABCDEF1234567890ABCDEF12", null, null, "--httpscertstorelocation:LocalMachine", "--httpscertstorename:My")]
    // Thumbprint with case-insensitive store values
    [InlineData("--httpscertthumbprint:ABCDEF1234567890ABCDEF1234567890ABCDEF12", null, null, "--httpscertstorelocation:currentuser", "--httpscertstorename:my")]
    // Certificate path with key path
    [InlineData(null, "--httpscertpath:/tmp/cert.pem", "--httpscertkeypath:/tmp/key.pem", null, null)]
    // Certificate path with key path with explicit validation mode
    [InlineData(null, "--httpscertpath:/tmp/cert.pem", "--httpscertkeypath:/tmp/key.pem", null, null, "--httpscertvalidationmode:Strict")]
    internal void CreateConfiguration_ValidServerCertificateArguments_Test(
    string thumbprintArgument,
    string certPathArgument,
    string certKeyPathArgument,
    string storeLocationArgument,
    string storeNameArgument,
    string validationModeArgument = null)
    {
    var appSettingsFilePath = AppSettingsFilePath;
        try
        {
            var portFromFile = "4567";
            var dataDirectoryFromFile = "Adapters/Platform";
            var appSettingsFileContent = CreateAppSettingsContent(portFromFile, dataDirectoryFromFile);

            File.WriteAllText(appSettingsFilePath, appSettingsFileContent);

            var argumentList = new List<string>();

            if (thumbprintArgument != null)
            {
                argumentList.Add(thumbprintArgument);
            }

            if (certPathArgument != null)
            {
                argumentList.Add(certPathArgument);
            }

            if (certKeyPathArgument != null)
            {
                argumentList.Add(certKeyPathArgument);
            }

            if (storeLocationArgument != null)
            {
                argumentList.Add(storeLocationArgument);
            }

            if (storeNameArgument != null)
            {
                argumentList.Add(storeNameArgument);
            }

            if (validationModeArgument != null)
            {
                argumentList.Add(validationModeArgument);
            }

            var config = CreateInstanceConfiguration([.. argumentList], out var error);
            using var configurationLifetime = config as IDisposable;
            Assert.Null(error);
            Assert.NotNull(config);

            if (thumbprintArgument != null)
            {
                var expectedThumbprint = ServerCertificateProvider.NormalizeThumbprint(
                    thumbprintArgument[ConfigurationConstants.ServerCertificateThumbprintParameter.Length..], out var normalizedThumbprint, out var errorMessage) ? normalizedThumbprint : null;

                Assert.Equal(expectedThumbprint, config.GetValue<string>(ConfigurationConstants.ServerCertificateThumbprintKey));
                Assert.Null(config.GetValue<string>(ConfigurationConstants.ServerCertificatePathKey));
                Assert.Null(config.GetValue<string>(ConfigurationConstants.ServerCertificateKeyPathKey));

                var expectedStoreLocation = storeLocationArgument != null
                    ? storeLocationArgument[ConfigurationConstants.ServerCertificateStoreLocationParameter.Length..]
                    : StoreLocation.LocalMachine.ToString();

                Assert.Equal(expectedStoreLocation, config.GetValue<string>(ConfigurationConstants.ServerCertificateStoreLocationKey), ignoreCase: true);

                var expectedStoreName = storeNameArgument != null
                    ? storeNameArgument[ConfigurationConstants.ServerCertificateStoreNameParameter.Length..]
                    : StoreName.My.ToString();

                Assert.Equal(expectedStoreName, config.GetValue<string>(ConfigurationConstants.ServerCertificateStoreNameKey), ignoreCase: true);
                Assert.Equal(CertificateSelectionMode.Store.ToString(), config.GetValue<string>(ConfigurationConstants.ServerCertificateSelectionModeKey), ignoreCase: true);
            }

            if (certPathArgument != null)
            {
                var expectedPath = certPathArgument[ConfigurationConstants.ServerCertificatePathParameter.Length..];
                var expectedKeyPath = certKeyPathArgument![ConfigurationConstants.ServerCertificateKeyPathParameter.Length..];

                Assert.Equal(expectedPath, config.GetValue<string>(ConfigurationConstants.ServerCertificatePathKey));
                Assert.Equal(expectedKeyPath, config.GetValue<string>(ConfigurationConstants.ServerCertificateKeyPathKey));                
                Assert.Equal(CertificateSelectionMode.Path.ToString(), config.GetValue<string>(ConfigurationConstants.ServerCertificateSelectionModeKey), ignoreCase: true);
            }
        }
        finally
        {
            if (File.Exists(appSettingsFilePath))
            {
                File.Delete(appSettingsFilePath);
            }
        }
    }

    [Theory]
    [InlineData("--httpshstsenabled:true", "--httpshstsmaxagedays:2", "--httpshstsincludesubdomains:true", "--httpshstspreload:true")]
    [InlineData("--httpshstsenabled:True", "--httpshstsmaxagedays:1", "--httpshstsincludesubdomains:False", "--httpshstspreload:False")]
    [InlineData("--httpshstsenabled:true", null, null, null)]
    [InlineData("--httpshstsenabled:false", null, null, null)]
    internal void CreateConfiguration_ValidHstsArguments_Test(
        string hstsEnabledArgument, 
        string hstsMaxAgeDaysArgument, 
        string hstsIncludeSubdomainsArgument, 
        string hstsPreloadArgument)
    {
        var appSettingsFilePath = AppSettingsFilePath;
        try
        {
            var portFromFile = "4567";
            var dataDirectoryFromFile = "Adapters/Platform";
            var appSettingsFileContent = CreateAppSettingsContent(portFromFile, dataDirectoryFromFile);

            File.WriteAllText(appSettingsFilePath, appSettingsFileContent);

            var argumentList = new List<string>();
            if (hstsEnabledArgument != null)
            {
                argumentList.Add(hstsEnabledArgument);
            }

            if (hstsMaxAgeDaysArgument != null)
            {
                argumentList.Add(hstsMaxAgeDaysArgument);
            }

            if (hstsIncludeSubdomainsArgument != null)
            {
                argumentList.Add(hstsIncludeSubdomainsArgument);
            }

            if (hstsPreloadArgument != null)
            {
                argumentList.Add(hstsPreloadArgument);
            }

            var config = CreateInstanceConfiguration([.. argumentList], out var error);
            using var configurationLifetime = config as IDisposable;
            Assert.Null(error);
            Assert.NotNull(config);

            if (hstsEnabledArgument != null)
            {
                var expectedValue = hstsEnabledArgument[ConfigurationConstants.HstsEnabledParameter.Length..];
                Assert.Equal(expectedValue, config.GetValue<string>(ConfigurationConstants.HstsEnabledKey));
            }

            if (hstsMaxAgeDaysArgument != null)
            {
                var expectedValue = hstsMaxAgeDaysArgument[ConfigurationConstants.HstsMaxAgeDaysParameter.Length..];
                Assert.Equal(expectedValue, config.GetValue<string>(ConfigurationConstants.HstsMaxAgeDaysKey));
            }

            if (hstsIncludeSubdomainsArgument != null)
            {
                var expectedValue = hstsIncludeSubdomainsArgument[ConfigurationConstants.HstsIncludeSubdomainsParameter.Length..];
                Assert.Equal(expectedValue, config.GetValue<string>(ConfigurationConstants.HstsIncludeSubdomainsKey));
            }   

            if (hstsPreloadArgument != null)
            {
                var expectedValue = hstsPreloadArgument[ConfigurationConstants.HstsPreloadParameter.Length..];
                Assert.Equal(expectedValue, config.GetValue<string>(ConfigurationConstants.HstsPreloadKey));
            }
        }
        finally
        {
            if (File.Exists(appSettingsFilePath))
            {
                File.Delete(appSettingsFilePath);
            }
        }
    }

    [Theory]
    [InlineData(null, CertificateValidationMode.Strict, true)]
    [InlineData("--HttpsCertValidationMode:AllowExpiredAndRevoked", CertificateValidationMode.AllowExpiredAndRevoked, true)]
    [InlineData("--HttpsCertValidationMode:allowExpiredAndRevoked", CertificateValidationMode.AllowExpiredAndRevoked, true)]
    [InlineData(null, CertificateValidationMode.Strict, false)]
    internal void CreateConfiguration_CertificateArguments_OverrideSettingsWithoutPersisting(
        string validationModeArgument,
        CertificateValidationMode expectedMode,
        bool hstsEnabled)

    {
        var instanceId = Guid.NewGuid().ToString("N");
        var settingsPath = Path.Combine(AppContext.BaseDirectory, $"appsettings.{instanceId}.json");
        var fileThumbprint = new string('A', 40);
        var launchThumbprint = new string('B', 40);
        var originalJson = $$"""
        {
          "ApplicationSettings": {
            "Https": {
              "ServerCertificate": {
                "SelectionMode": "Store",
                "Thumbprint": "{{fileThumbprint}}",
                "ValidationMode": "Strict"
              },
              "Hsts": {
                "Enabled": true
              }
            }
          }
        }
        """;

        try
        {
            File.WriteAllText(settingsPath, originalJson);
            var args = new List<string>
            {
                $"--instance:{instanceId}",
                $"--HttpsCertThumbprint:{launchThumbprint}",
                $"--HttpsHstsEnabled:" + (hstsEnabled ? "true" : "false")
            };

            if (validationModeArgument is not null)
            {
                args.Add(validationModeArgument);
            }

            var config = CommandLineArgumentHelper.CreateConfiguration([.. args], out var error, out _, out _, out _);
            using var configLifetime = config as IDisposable;
            Assert.Null(error);
            Assert.NotNull(config);
            Assert.Equal(launchThumbprint, config[ConfigurationConstants.ServerCertificateThumbprintKey]);
            Assert.Equal(expectedMode, config.GetValue<CertificateValidationMode>(ConfigurationConstants.ServerCertificateValidationModeKey));
            Assert.Equal(hstsEnabled, config.GetValue<bool>(ConfigurationConstants.HstsEnabledKey));
            Assert.Equal(originalJson, File.ReadAllText(settingsPath));
        }
        finally
        {
            File.Delete(settingsPath);
        }
    }

    [Fact]
    internal void CreateConfiguration_WindowsBetaArguments_OverrideSettingsTogether()
    {
        var instanceId = Guid.NewGuid().ToString("N");
        var settingsPath = Path.Combine(AppContext.BaseDirectory, $"appsettings.{instanceId}.json");
        try
        {
            File.WriteAllText(settingsPath, """
                {"ApplicationSettings":{"Authentication":{"Mode":"None"},"Authorization":{"AccessAdapter":{"Kerberos":{"LocalGroup":{"Name":"Old Group","Sid":"S-1-5-21-1"}}}}}}
                """);
            var configuration = CommandLineArgumentHelper.CreateConfiguration(
                [$"--instance:{instanceId}", "--AUTHMODE:kerberos", "--kerberoslocalgroup:AVEVA Adapter API Users", "--kerberoslocalgroupsid:S-1-5-21-123",
                    """--apiallowedhosts:["adapter.example.com"]""",
                    "--httpscertthumbprint:ABCDEF1234567890ABCDEF1234567890ABCDEF12"],
                out var error, out _, out _, out var certificateSelectionOverridden);
            using var configurationLifetime = configuration as IDisposable;

            Assert.Null(error);
            Assert.NotNull(configuration);
            Assert.True(certificateSelectionOverridden);
            Assert.Equal("Kerberos", configuration[ConfigurationConstants.AuthModeKey]);
            Assert.Equal("""["adapter.example.com"]""", configuration[ConfigurationConstants.ApplicationRequestOriginValidationAllowedHostsKey]);
            Assert.Equal("AVEVA Adapter API Users", configuration[ConfigurationConstants.KerberosLocalGroupNameKey]);
            Assert.Equal("S-1-5-21-123", configuration[ConfigurationConstants.KerberosLocalGroupSidKey]);
            Assert.Equal("ABCDEF1234567890ABCDEF1234567890ABCDEF12", configuration[ConfigurationConstants.ServerCertificateThumbprintKey]);
        }
        finally
        {
            File.Delete(settingsPath);
        }
    }

    [Theory]
    [InlineData("--authmode")]
    [InlineData("--authmode:")]
    [InlineData("--authmode:Bearer")]
    [InlineData("--authmode:1")]
    internal void CreateConfiguration_InvalidBetaAuthMode_RejectsStartup(string argument)
    {
        var instanceId = Guid.NewGuid().ToString("N");
        var settingsPath = Path.Combine(AppContext.BaseDirectory, $"appsettings.{instanceId}.json");
        try
        {
            File.WriteAllText(settingsPath, "{\"ApplicationSettings\":{\"Authentication\":{\"Mode\":\"None\"}}}");
            var configuration = CommandLineArgumentHelper.CreateConfiguration([$"--instance:{instanceId}", argument], out var error);

            Assert.Null(configuration);
            Assert.Contains("--authmode", error, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(settingsPath);
        }
    }

    [Theory]
    [InlineData("--kerberoslocalgroup:")]
    [InlineData("--kerberoslocalgroup:   ")]
    [InlineData("--kerberoslocalgroupsid:")]
    [InlineData("--kerberoslocalgroup")]
    [InlineData("--KERBEROSLOCALGROUPSID")]
    internal void CreateConfiguration_EmptyKerberosArgument_ReturnsError(string argument)
    {
        var instanceId = Guid.NewGuid().ToString("N");
        var settingsPath = Path.Combine(AppContext.BaseDirectory, $"appsettings.{instanceId}.json");
        try
        {
            File.WriteAllText(settingsPath, "{\"ApplicationSettings\":{}}");
            var configuration = CommandLineArgumentHelper.CreateConfiguration(
                [$"--instance:{instanceId}", argument], out var error, out _, out _, out _);
            Assert.Null(configuration);
            Assert.Contains("Invalid input provided for startup argument", error, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(settingsPath);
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
        Assert.Contains(expectedArgument, error, StringComparison.Ordinal);
        Assert.Contains("requires authentication mode Kerberos", error, StringComparison.Ordinal);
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

    private static IConfiguration CreateAuthConfiguration(string fileMode, string[] arguments, out string error)
    {
        var instanceId = Guid.NewGuid().ToString("N");
        var appSettingsFilePath = Path.Combine(AppContext.BaseDirectory, $"appsettings.{instanceId}.json");
        var authentication = fileMode == null ? string.Empty : $"\"Authentication\":{{\"Mode\":\"{fileMode}\"}}";
        try
        {
            File.WriteAllText(appSettingsFilePath, $"{{\"ApplicationSettings\":{{{authentication}}}}}");
            using var configuration = CommandLineArgumentHelper.CreateConfiguration(
                [$"--instance:{instanceId}", .. arguments], out error) as ConfigurationRoot;
            return configuration == null
                ? null
                : new ConfigurationBuilder().AddInMemoryCollection(configuration.AsEnumerable()).Build();
        }
        finally
        {
            File.Delete(appSettingsFilePath);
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
