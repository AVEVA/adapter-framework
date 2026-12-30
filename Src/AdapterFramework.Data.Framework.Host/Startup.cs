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
using System.Linq;
using System.Net;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using AdapterFramework.Data.Framework.Abstractions.Administration;
using AdapterFramework.Data.Framework.Abstractions.Components;
using AdapterFramework.Data.Framework.Abstractions.Configuration;
using AdapterFramework.Data.Framework.Abstractions.Constants;
using AdapterFramework.Data.Framework.Abstractions.DataFlow;
using AdapterFramework.Data.Framework.Abstractions.Diagnostics;
using AdapterFramework.Data.Framework.Abstractions.General;
using AdapterFramework.Data.Framework.Abstractions.Logging;
using AdapterFramework.Data.Framework.Abstractions.Management;
using AdapterFramework.Data.Framework.Abstractions.MessageProcessing;
using AdapterFramework.Data.Framework.Abstractions.Security;
using AdapterFramework.Data.Framework.Abstractions.Services;
using AdapterFramework.Data.Framework.CancellationTokenService;
using AdapterFramework.Data.Framework.Common;
using AdapterFramework.Data.Framework.Common.Security;
using AdapterFramework.Data.Framework.ComponentIdProvider;
using AdapterFramework.Data.Framework.Compression;
using AdapterFramework.Data.Framework.ConfigurationProvider;
using AdapterFramework.Data.Framework.ConfigurationProvider.Converters;
using AdapterFramework.Data.Framework.DataProtectionProvider;
using AdapterFramework.Data.Framework.DataProtector;
using AdapterFramework.Data.Framework.Diagnostics;
using AdapterFramework.Data.Framework.EndpointManager;
using AdapterFramework.Data.Framework.Extensions;
using AdapterFramework.Data.Framework.Host.Authentication;
using AdapterFramework.Data.Framework.Host.ComponentServices;
using AdapterFramework.Data.Framework.Host.Configuration;
using AdapterFramework.Data.Framework.Host.Helpers;
using AdapterFramework.Data.Framework.Host.Interfaces;
using AdapterFramework.Data.Framework.Host.SystemMiddleware;
using AdapterFramework.Data.Framework.Logger;
using AdapterFramework.Data.Framework.MessageProcessor;
using AdapterFramework.Data.Framework.Messages.Awaitable;
using AdapterFramework.Data.Framework.Registry;
using AdapterFramework.Data.Framework.Serialization;
using Microsoft.AspNetCore.Authentication.Negotiate;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using IConfigurationProvider = AdapterFramework.Data.Framework.Abstractions.Configuration.IConfigurationProvider;

namespace AdapterFramework.Data.Framework.Host;

public class Startup
{
    #region Private Constants

    private const int FailFastDelay = 500;
    private const string FailFastMessage = "System level reset is being performed.";

    #endregion

    #region Private Fields

    private JsonConfigurationProvider _configurationProvider;
    private readonly IConfiguration _appSettingsConfiguration;
    private readonly IPAddress _bindAddress;
    private readonly string _clientFacingHostName;
    private IEnumerable<Type> _sinkImplementations;
    private IEnumerable<Type> _adapterImplementations;
    private IEnumerable<Type> _edgeServiceImplementations;
    private ILogManager _logManager;
    private bool _authenticationEnabled = true;

    #endregion

    #region Public Methods

    public Startup(IConfiguration appSettingsConfiguration, ILogManager logManager, IPAddress bindAddress, string clientFacingHostName)
    {
        ThrowHelper.ThrowIfArgumentNull(appSettingsConfiguration, nameof(appSettingsConfiguration));
        ThrowHelper.ThrowIfArgumentNull(logManager, nameof(logManager));
        ThrowHelper.ThrowIfArgumentNull(bindAddress, nameof(bindAddress));
        ThrowHelper.ThrowIfArgumentNull(clientFacingHostName, nameof(clientFacingHostName));
        _appSettingsConfiguration = appSettingsConfiguration;
        _logManager = logManager;
        _bindAddress = bindAddress;
        _clientFacingHostName = clientFacingHostName;
    }

    public void ConfigureServices(IServiceCollection services)
    {
        _configurationProvider = new JsonConfigurationProvider(SystemHost.ApplicationDataDirectory);
        var requestProtectionOptions = RequestProtectionOptions.Create(_appSettingsConfiguration, _bindAddress, _clientFacingHostName);
        var contentSecurityPolicyOptions = new ContentSecurityPolicyOptions
        {
            ContentSecurityPolicy = _appSettingsConfiguration.GetValue<string>(ConfigurationConstants.ApplicationSecurityHeadersContentSecurityPolicyKey),
        };

        if (_configurationProvider.TryGetConfiguration(EdgeSystemConstants.SystemComponentId, EdgeSystemConstants.SystemLevelResetMarkerFile,
            typeof(object), out _, out _))
        {
            EdgeSystemHelper.PerformSystemReset(_configurationProvider);
        }

        string healthPrefix = null;

        if (_configurationProvider.TryGetConfiguration<GeneralConfiguration>(EdgeSystemConstants.SystemComponentId,
            EdgeSystemConstants.GeneralFacetName, out var generalConfiguration, out _))
        {
            healthPrefix = generalConfiguration.HealthPrefix;
        }

        var serviceName = _configurationProvider.GetCommonApplicationDataDirectoryName();
        var applicationManifest = new ApplicationManifest(SystemHost.Port, SystemHost.BaseAddress, healthPrefix, SystemHost.MachineName, serviceName, SystemHost.OmfVersion);

        services.Configure<KestrelServerOptions>(options =>
        {
            options.AllowSynchronousIO = true;
            options.ConfigureEndpointDefaults(o => o.Protocols = HttpProtocols.Http1);
        });

        services.AddHstsFromSettings(SystemHost.HstsSettings);

        services.AddSingleton<IRequestMetricsTracker, RequestMetricsTracker>();
        services.AddRouting();
        services.AddSingleton(contentSecurityPolicyOptions);
        services.AddSingleton(requestProtectionOptions);
        services.AddCors(options =>
        {
            options.AddDefaultPolicy(policy =>
            {
                policy.AllowAnyHeader();
                policy.AllowAnyMethod();

                if (requestProtectionOptions.AllowedOrigins.Any())
                {
                    policy.WithOrigins(requestProtectionOptions.AllowedOrigins.ToArray());
                }
                else
                {
                    policy.SetIsOriginAllowed(_ => false);
                }
            });
        });

        // Here is the system logger that will be registered which was created earlier in the SystemHost.
        var edgeSystemLogger = _logManager.GetOrCreateLogger(EdgeSystemConstants.SystemLogSourceName);
        if (edgeSystemLogger is not IRequestAuditLogger requestAuditLogger)
        {
            throw new InvalidOperationException("The System logger must support request audit events.");
        }

        if (SystemHost.EnforceBetaTimeout)
        {
            EdgeSystemHelper.ExitWhenBetaTimeoutExpired(SystemHost.BetaTimeoutDate, edgeSystemLogger);
        }

        var loggerConfigurator = _logManager.GetLoggerConfigurator(EdgeSystemConstants.SystemLogSourceName);
        var componentIdService = new ComponentIdService(_configurationProvider, applicationManifest);

        // Register services for objects already instantiated
        services.AddSingleton<IConfigurationProvider>(_configurationProvider);
        services.AddSingleton<IApplicationManifest>(applicationManifest);

        // System logger, classes should only have an ILogger in their constructor if they need the system logger.
        // Otherwise they should use ILogManager and get their logger from that.
        services.AddSingleton(edgeSystemLogger);
        services.AddSingleton(requestAuditLogger);
        services.AddSingleton(loggerConfigurator);
        services.AddSingleton<ILogManager>(_logManager);
        services.AddSingleton<IComponentIdService>(componentIdService);

        // Register services for classes that do not require explicit instantiation
        services.AddSingleton<IRuntimeConfigurationRegistry, RuntimeConfigurationRegistry>();
        services.AddSingleton<IRuntimeAdministrationRegistry, RuntimeAdministrationRegistry>();
        services.AddSingleton<IRuntimeManagementRegistry, RuntimeManagementRegistry>();
        services.AddSingleton<IDataProtectionProvider, ProtectionProvider>();
        services.AddSingleton<IConfigurationProtector, ConfigurationProtector>();
        services.AddSingleton<IInternalDataProtector, EdgeDataProtector>();
        services.AddSingleton<ICompressor, GZipCompressor>();
        services.AddSingleton<ISerializer, OmfJsonSerializer>();
        services.AddSingleton<IOmfWriterFactory, OmfWriterFactory>();
        services.AddSingleton(_ => new OmfAwaitableCoordinator(SystemHost.MaxActiveAwaitableScopes));
        services.AddSingleton<OmfEndpointManager>();
        services.AddSingleton<IOmfHealthEndpointManager>(sp => sp.GetRequiredService<OmfEndpointManager>());
        services.AddSingleton<IOmfEndpointManager>(sp => sp.GetRequiredService<OmfEndpointManager>());
        services.AddSingleton<IHealthMessageProcessor, HealthMessageProcessor>();
        services.AddSingleton<IAllowRequestsManager, AllowRequestsManager>();
        services.AddSingleton<IEdgeDiagnosticsService, EdgeDiagnosticsService>();
        services.AddSingleton<ICancellationTokenService, CancellationTokenProvider>();
        services.AddSingleton<IEdgeComponentsRepository, EdgeComponentsRepository>();
        services.AddSingleton<IEdgeComponentsOperationService, EdgeComponentsOperationService>();
        services.AddSingleton<SecretsManager>();
        services.AddSingleton<IEdgeDataProtector>(x => x.GetRequiredService<SecretsManager>());
        services.AddSingleton<ISecretsManager>(x => x.GetRequiredService<SecretsManager>());

        // Set up Authentication and Authorization
        var authenticationMode = _appSettingsConfiguration.GetValue<string>(ConfigurationConstants.AuthModeKey);
        AuthorizationPolicy accessAdapterPolicy = null;

        ConfigurationConstants.AuthModeEnum? authenticationModeEnum =
            ParseAuthenticationMode(authenticationMode);
        switch (authenticationModeEnum)
        {
            case ConfigurationConstants.AuthModeEnum.Kerberos:
                // Read Kerberos settings from appsettings and startup arguments
                var accessAdapterSection = _appSettingsConfiguration.GetSection(AccessAdapterAuthorizationOptions.SectionName);

                // Validate before component discovery so invalid settings fail startup before any components are loaded
                var accessAdapterOptions = ValidateKerberosOptions(edgeSystemLogger, accessAdapterSection);

                services.AddSingleton<IGroupMembershipEvaluator, WindowsGroupMembershipEvaluator>();
                services.AddSingleton<IRequestAuditSubjectResolver, WindowsRequestAuditSubjectResolver>();
                services.AddSingleton<
                    IAuthorizationHandler,
                    AccessAdapterAuthorizationHandler>();

                // Register the validated instance rather than binding lazily, so later edits to appsettings
                // cannot take effect without validation; these settings apply on restart only.
                services.AddSingleton(Options.Create(accessAdapterOptions));

                accessAdapterPolicy = CreateAccessAdapterPolicy();
                _authenticationEnabled = true;

                // Register Negotiate (Kerberos with NTLM fallback) authentication
                services
                    .AddAuthentication(NegotiateDefaults.AuthenticationScheme)
                    .AddNegotiate(options =>
                    {
                        options.PersistKerberosCredentials = false;
                        options.PersistNtlmCredentials = false;

                        options.Events.OnAuthenticated = context =>
                        {
                            return Task.CompletedTask;
                        };
                        options.Events.OnAuthenticationFailed = context =>
                            WindowsRequestAuditSubjectResolver.RecordAuthenticationFailure(context.HttpContext);
                    });

                services.AddAuthorization(options =>
                {
                    options.AddPolicy(
                        ConfigurationConstants.DefaultAuthorizationPolicy,
                        accessAdapterPolicy);

                    options.DefaultPolicy = accessAdapterPolicy;
                    options.FallbackPolicy = accessAdapterPolicy;
                });
                break;
            case ConfigurationConstants.AuthModeEnum.None:
                if (!HostHelper.IsLoopback(_bindAddress))
                {
                    throw new ApplicationSettingsException("\"None\" authentication mode is only supported on loopback-only binds. Please add an authentication method or update your bind address.");
                }
                else
                {
                    _authenticationEnabled = false;
                }
                break;
            default:
                throw new ApplicationSettingsException($"Unsupported value '{authenticationMode}' for '{ConfigurationConstants.AuthModeKey}'. Supported values: {ConfigurationConstants.AuthModeEnum.Kerberos}.");
        }

        // Add System configuration controller
        var mvcBuilder = services.AddMvc();
        mvcBuilder.AddApplicationPart(typeof(SystemConfigurationController).Assembly);
        mvcBuilder.AddJsonOptions(options =>
        {
            options.JsonSerializerOptions.Converters.Add(new FlagEnumConverter<StreamProperties>(() => StreamProperties.All));
            options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: true));
            options.JsonSerializerOptions.Converters.Add(new StringToTimeSpanConverter());
            options.JsonSerializerOptions.PropertyNameCaseInsensitive = true;
        });

        var componentRegistrationDependencies = new Dictionary<Type, object>()
        {
            { typeof(ILogger), edgeSystemLogger },
            { typeof(ILogManager), _logManager },
            { typeof(IConfigurationProvider), _configurationProvider },
            { typeof(IComponentIdService), componentIdService },
        };

        // Register available adapters
        _adapterImplementations = Services.GetComponentImplementations<IEdgeAdapter>(_configurationProvider,
            EdgeSystemConstants.AdapterDllNameBase, edgeSystemLogger);

        Services.AddTransient<IEdgeAdapter>(services, _adapterImplementations);

        // Register failover service provider if available.
        var failoverServiceProviderImplementation = Services.GetComponentImplementations<IFailoverServiceProvider>(_configurationProvider,
            EdgeSystemConstants.FailoverServiceDllFullName, edgeSystemLogger);

        Services.AddSingleton<IFailoverServiceProvider>(services, failoverServiceProviderImplementation);

        // Register Storage Sinks - based upon system configuration
        _sinkImplementations = Services.GetSinkProviderImplementations(_configurationProvider, edgeSystemLogger, applicationManifest);
        Services.AddSingleton<ISinkProvider>(services, _sinkImplementations);

        // Register Edge Service implementations when available
        _edgeServiceImplementations = Services.GetComponentImplementations<IEdgeService>(_configurationProvider, EdgeSystemConstants.AdapterFrameworkDllNameBase, edgeSystemLogger);
        Services.AddSingleton<IEdgeService>(services, _edgeServiceImplementations);

        // Invoke AddComponent method to allow components to register custom dependencies
        Services.Add(services, _sinkImplementations, componentRegistrationDependencies);
        Services.Add(services, _adapterImplementations, componentRegistrationDependencies);
        Services.Add(services, failoverServiceProviderImplementation, componentRegistrationDependencies);
        Services.Add(services, _edgeServiceImplementations, componentRegistrationDependencies);

        // Register background activities
        services.AddHostedService<HostedComponentsService>();
    }

    internal static AuthorizationPolicy CreateAccessAdapterPolicy()
    {
        return new AuthorizationPolicyBuilder()
            .RequireAuthenticatedUser()
            .AddRequirements(new AccessAdapterRequirement())
            .Build();
    }

    // This method gets called by the runtime. Use this method to configure the HTTP request pipeline.
    public void Configure(IApplicationBuilder app)
    {
        ThrowHelper.ThrowIfArgumentNull(app, nameof(app));

        app.UseRequestAuditMiddleware();
        app.UseHstsMiddleware(SystemHost.HstsSettings);
        app.UseAllowRequestsMiddleware();
        app.UseRequestMetricsMiddleware();
        app.UseContentSecurityPolicyMiddleware();
        app.UseRequestProtectionMiddleware();

        app.UseCors();

        app.UseRouting();
        if (_authenticationEnabled)
        {
            app.UseAuthentication();
            app.UseAuthorization();
        }

        // Invoke UseComponent method to allow components to perform custom setup
        Services.Use(app, _sinkImplementations);
        Services.Use(app, _adapterImplementations);
        Services.Use(app, _edgeServiceImplementations);

        app.UseEndpoints(endpoints =>
        {
            endpoints.MapControllers();
        });

        RegisterSystemAdministrationActions(app.ApplicationServices.GetRequiredService<IRuntimeAdministrationRegistry>());
    }

    #endregion

    #region Private Methods

    private static ConfigurationConstants.AuthModeEnum? ParseAuthenticationMode(string authenticationMode)
    {
        if (string.IsNullOrWhiteSpace(authenticationMode))
        {
            return ConfigurationConstants.AuthModeEnum.None;
        }

        var parsedSuccessfully = Enum.TryParse(
            authenticationMode,
            true,
            out ConfigurationConstants.AuthModeEnum parsed);

        return parsedSuccessfully && Enum.IsDefined(parsed)
            ? parsed
            : null;
    }

    private AccessAdapterAuthorizationOptions ValidateKerberosOptions(ILogger systemLogger, IConfigurationSection accessAdapterSection)
    {
        var options = new AccessAdapterAuthorizationOptions();
        BindAccessAdapterOptions(options, accessAdapterSection);

        IValidateOptions<AccessAdapterAuthorizationOptions> validator =
            new KerberosOptionsStartupValidator(systemLogger, _appSettingsConfiguration);
        var result = validator.Validate(Options.DefaultName, options);
        if (result.Failed)
        {
            throw new OptionsValidationException(
                Options.DefaultName,
                typeof(AccessAdapterAuthorizationOptions),
                result.Failures);
        }

        return options;
    }

    private static void BindAccessAdapterOptions(AccessAdapterAuthorizationOptions options, IConfigurationSection accessAdapterSection)
    {
        try
        {
            accessAdapterSection.Bind(
                options,
                bindOptions => bindOptions.ErrorOnUnknownConfiguration = true);
        }
        catch (InvalidOperationException ex)
        {
            throw new ApplicationSettingsException(
                $"Invalid configuration in '{AccessAdapterAuthorizationOptions.SectionName}'.",
                ex);
        }
    }

    private static async Task FailFastAsync()
    {
        await Task.Delay(FailFastDelay);

        Environment.FailFast(FailFastMessage);
    }

    private void RegisterSystemAdministrationActions(IRuntimeAdministrationRegistry runtimeAdministrationRegistry)
    {
        runtimeAdministrationRegistry.RegisterComponentCallbackFunction(EdgeSystemConstants.SystemComponentId, EdgeSystemConstants.ResetFunctionName, PerformSystemLevelResetAsync);
    }

    private Task PerformSystemLevelResetAsync()
    {
        _configurationProvider.TrySaveConfiguration(EdgeSystemConstants.SystemComponentId, EdgeSystemConstants.SystemLevelResetMarkerFile,
            new object(), out _);

        _ = FailFastAsync();

        return Task.CompletedTask;
    }

    #endregion
}
