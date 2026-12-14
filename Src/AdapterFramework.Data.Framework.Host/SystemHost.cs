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
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using AdapterFramework.Data.DataModel;
using AdapterFramework.Data.Framework.Abstractions.Configuration;
using AdapterFramework.Data.Framework.Abstractions.Constants;
using AdapterFramework.Data.Framework.Abstractions.Logging;
using AdapterFramework.Data.Framework.Common.Helpers;
using AdapterFramework.Data.Framework.ConfigurationProvider;
using AdapterFramework.Data.Framework.Extensions;
using AdapterFramework.Data.Framework.Host.Configuration;
using AdapterFramework.Data.Framework.Host.Helpers;
using AdapterFramework.Data.Framework.Logger;
using AdapterFramework.Data.Framework.Messages.Awaitable;
using IConfigurationProvider = AdapterFramework.Data.Framework.Abstractions.Configuration.IConfigurationProvider;

[assembly: InternalsVisibleTo("AdapterFramework.Data.Framework.Host.Tests")]
[assembly: InternalsVisibleTo("DynamicProxyGenAssembly2")]
namespace AdapterFramework.Data.Framework.Host;

public static class SystemHost
{
    private const string AspNetLogSourceName = "ASP.Net Core Platform";
    private const string DefaultServiceName = "AVEVA Adapter Framework";
    private const long MaxRequestBodySizeBytes = 64_000_000;
    private static IConfiguration _configuration;
    private static string _loggingDirectoryPath;
    private static LogManager _logManager;
    private static ILogger _systemLogger;
    private static ILogger _aspNetLogger;

    public static bool EnforceBetaTimeout { get; private set; }

    public static DateTime? BetaTimeoutDate { get; private set; }

    public static string ApplicationDataDirectory { get; private set; }

    public static int Port { get; private set; }

    public static string BaseAddress { get; private set; }

    public static string MachineName { get; private set; }

    public static OmfVersion OmfVersion { get; private set; }

    /// <summary>
    /// Gets the maximum number of awaitable scopes that can be active at once, from the <c>ApplicationSettings:MaxActiveAwaitableScopes</c> setting.
    /// </summary>
    public static int MaxActiveAwaitableScopes { get; private set; } = OmfAwaitableCoordinator.DefaultMaxActiveScopes;

    public static async Task RunAsync(string[] args, bool enforceBetaTimeout, DateTime? betaTimeoutDate = null, OmfVersion omfVersion = OmfVersion.Omf12)
    {
        ThrowHelper.ThrowIfArgumentNull(args, nameof(args));

        EnforceBetaTimeout = enforceBetaTimeout;
        BetaTimeoutDate = betaTimeoutDate;
        OmfVersion = omfVersion;

        _configuration = CommandLineArgumentHelper.CreateConfiguration(
            args,
            out var configErrorMessage);
        if (_configuration == null)
        {
            Console.WriteLine(configErrorMessage);
            return;
        }

        ApplicationDataDirectory = _configuration.GetValue<string>(ConfigurationConstants.ApplicationDataDirectoryKey);
        MachineName = _configuration.GetValue<string>(ConfigurationConstants.DeviceNameKey) ?? SystemInformationResolver.GetMachineName();

        var configurationProvider = new JsonConfigurationProvider(ApplicationDataDirectory);
        _loggingDirectoryPath = GetLoggingDirectoryPath(configurationProvider);
        _logManager = new LogManager(configurationProvider);
        _systemLogger = _logManager.GetOrCreateLogger(EdgeSystemConstants.SystemLogSourceName);

        try
        {
            var hostBuilder = CreateHostBuilder(args);
            switch (Environment.OSVersion.Platform)
            {
                case PlatformID.Win32NT:
                    // Setting service name as a workaround to avoid occasional ungraceful shutdown.
                    // https://github.com/dotnet/runtime/issues/62579
                    await hostBuilder.UseWindowsService(
                            windowsServiceOptions => windowsServiceOptions.ServiceName = DefaultServiceName)
                        .Build().RunAsync();
                    break;
                case PlatformID.Unix:
                    await hostBuilder.UseSystemd().Build().RunAsync();
                    break;
                default:
                    _systemLogger?.LogWarning("The application doesn't support running on '{Platform}' platform as a service. The application starts interactively.",
                        Environment.OSVersion.Platform);

                    await hostBuilder.Build().RunAsync();
                    break;
            }
        }
        catch (Exception ex) when (ex is OptionsValidationException or ApplicationSettingsException)
        {
            Environment.ExitCode = 1;
            _systemLogger?.LogCritical(ex, "Adapter startup configuration is invalid. The adapter is shutting down.");
            return;
        }
        catch (Exception ex)
        {
            if (ex is HostInitializationException)
            {   
                _systemLogger?.LogCritical(ex.InnerException, ex.Message);
                Environment.Exit(1);
            }

            if (ex.InnerException is AddressInUseException)
            {
                // We don't want to restart in this case, so the exception is only logged.
                _systemLogger?.LogCritical(ex.InnerException, "Specified port is already in use.");
                return;
            }

            _systemLogger?.LogCritical(ex, "Unexpected exception occurred.");
            throw;
        }
    }

    private static IHostBuilder CreateHostBuilder(string[] args)
    {
        IPAddress bindAddress = null;
        HostNameSet hostNames = null;
        try
        {
            // If bind address is not set and authentication mode is None, default to loopback address
            var authMode = _configuration.GetValue<string>(ConfigurationConstants.AuthModeKey);
            ConfigurationConstants.AuthModeEnum? authModeEnum =
                Enum.TryParse(authMode, true, out ConfigurationConstants.AuthModeEnum parsed) ? parsed : null;
            if ((authModeEnum is null || authModeEnum == ConfigurationConstants.AuthModeEnum.None) &&
                string.IsNullOrWhiteSpace(_configuration[ConfigurationConstants.ApplicationBindAddressKey]))
            {
                _configuration[ConfigurationConstants.ApplicationBindAddressKey] = ConfigurationConstants.LoopbackBindAddr;
            }

            bindAddress = EdgeSystemHelper.GetBindAddress(_configuration);
            Port = EdgeSystemHelper.GetHttpsPort(_configuration);
            MaxActiveAwaitableScopes = EdgeSystemHelper.GetMaxActiveAwaitableScopes(_configuration);

            hostNames = HostNameResolver.Resolve();
            if (hostNames.FQDN is null)
            {
                _systemLogger.LogWarning("Could not resolve the FQDN for {ShortName}. Using the short name for the base address and certificate name checks.", hostNames.ShortName);
            }

            // Loopback binds are only reachable via 127.0.0.1; otherwise use the host name the certificate is issued for.
            var baseHost = HostHelper.IsLoopback(bindAddress) ? ConfigurationConstants.LoopbackBindAddr : hostNames.FQDN ?? hostNames.ShortName;
            BaseAddress = string.Format(CultureInfo.InvariantCulture, ConfigurationConstants.BaseUri, baseHost, Port);
        }
        catch (Exception e)
        {            
            throw new HostInitializationException("Critical error occurred while initializing the host.", e);
        }

        return Microsoft.Extensions.Hosting.Host.CreateDefaultBuilder(args)
            .ConfigureServices((_, services) =>
            {
                // see here: https://docs.microsoft.com/en-us/aspnet/core/fundamentals/host/generic-host?view=aspnetcore-3.1
                // and here: https://andrewlock.net/introducing-ihostlifetime-and-untangling-the-generic-host-startup-interactions/
                // for information regarding host startup/shutdown issues.
                services.Configure<HostOptions>(option =>
                {
                    option.ShutdownTimeout = TimeSpan.FromMinutes(5);
                });                
            })
            .ConfigureAppConfiguration((_, configurationBuilder) =>
            {
                // Configuration from appsettings(.<instance>).json + startup arguments, as resolved before host creation.
                configurationBuilder.AddConfiguration(_configuration);
            })
            .ConfigureWebHostDefaults(webBuilder =>
            {
                webBuilder.UseStartup(context => new Startup(context.Configuration, _logManager));
                webBuilder.UseContentRoot(Path.GetDirectoryName(AppContext.BaseDirectory) ?? string.Empty);
                webBuilder.ConfigureLogging((logging) =>
                {
                    logging.ClearProviders();
                    var loggerConfiguration = new LoggerConfiguration()
                    {
                        LogLevel = LogLevel.Warning,
                    };

                    _aspNetLogger = new DataFrameworkLogger(AspNetLogSourceName, loggerConfiguration, _loggingDirectoryPath);
                    logging.AddProvider(new EdpAspNetLoggingProvider(_aspNetLogger));
                });
                webBuilder.ConfigureKestrel(serverOptions =>
                {
                    serverOptions.Limits.MaxRequestBodySize = MaxRequestBodySizeBytes;

                    ServerCertificateSettings serverCertificateSettings = null;
                    CertificateRotationState certRotationState = null;

                    try
                    {
                        serverCertificateSettings = EdgeSystemHelper.GetServerCertificateSettings(_configuration);
                        certRotationState = CertificateRotationState.Initialize(serverCertificateSettings, hostNames, _systemLogger);
                    }
                    catch (Exception e)
                    {
                        throw new HostInitializationException("Failed to load the HTTPS server certificate.", e);
                    }

                    serverOptions.Listen(bindAddress, Port, listenOptions =>
                    {
                        listenOptions.UseHttps(new TlsHandshakeCallbackOptions
                        {
                            OnConnection = _ => ValueTask.FromResult(new SslServerAuthenticationOptions
                            {
                                ServerCertificateContext = certRotationState.GetCurrentContext()
                            })
                        });

                        listenOptions.Protocols = HttpProtocols.Http1;
                    });
                });                
            });
    }

    private static string GetLoggingDirectoryPath(IConfigurationProvider configurationProvider)
    {
        return Path.Combine(configurationProvider.GetCommonApplicationDataDirectoryPath(), EdgeSystemConstants.LoggingDirectoryName, " ").TrimEnd();
    }
}
