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
            var config = CommandLineArgumentHelper.CreateConfiguration([.. argumentList], out var error, out var _);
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
        var appSettingsFilePath = AppContext.BaseDirectory + "appsettings.json";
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

            var config = CommandLineArgumentHelper.CreateConfiguration(argumentList.ToArray(), out var error, out var _);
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
        var appSettingsFilePath = AppContext.BaseDirectory + "appsettings.json";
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

            var config = CommandLineArgumentHelper.CreateConfiguration([.. argumentList], out var error, out var _);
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

            var config = CommandLineArgumentHelper.CreateConfiguration([.. argumentList], out var error, out var _);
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
        var appSettingsFilePath = AppContext.BaseDirectory + "appsettings.json";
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

            var config = CommandLineArgumentHelper.CreateConfiguration([.. argumentList], out var error, out var _);
            Assert.Null(error);
            Assert.NotNull(config);

            if (thumbprintArgument != null)
            {
                var expectedThumbprint = ServerCertificateProvider.NormalizeThumbprint(
                    thumbprintArgument[ConfigurationConstants.ServerCertificateThumbprintParameter.Length..]);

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
        var appSettingsFilePath = AppContext.BaseDirectory + "appsettings.json";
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

            var config = CommandLineArgumentHelper.CreateConfiguration([.. argumentList], out var error, out var _);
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
