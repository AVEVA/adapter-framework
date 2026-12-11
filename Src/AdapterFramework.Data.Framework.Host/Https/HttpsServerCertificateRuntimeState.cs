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
using System.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using AdapterFramework.Data.Framework.Host.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;

namespace AdapterFramework.Data.Framework.Host.Https;

internal sealed class HttpsServerCertificateRuntimeState : IDisposable
{
    private const int CertificateReloadDebounceMilliseconds = 5000;
    private static readonly TimeSpan ConfiguredCertificateRetryInterval = TimeSpan.FromHours(24);
    private static readonly int[] ExpirationWarningThresholdDays = [30, 14, 7, 1];

    private readonly object _sync = new();
    private readonly IConfiguration _configuration;
    private readonly ILogger _logger;
    private readonly Func<DateTime> _utcNowProvider;

    private IDisposable _configurationChangeSubscription;
    private FileSystemWatcher _certificateFileWatcher;
    private Timer _debounceTimer;
    private Timer _retryTimer;

    private X509Certificate2 _activeCertificate;
    private X509Certificate2 _lastKnownGoodCertificate;
    private bool _isUnavailable;
    private bool _isServingLastKnownGood;
    private readonly HashSet<string> _expirationWarningsLogged = new(StringComparer.InvariantCultureIgnoreCase);

    public HttpsServerCertificateRuntimeState(
        IConfiguration configuration,
        ILogger logger,
        Func<DateTime> utcNowProvider = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(logger);

        _configuration = configuration;
        _logger = logger;
        _utcNowProvider = utcNowProvider ?? (() => DateTime.UtcNow);
    }

    public X509Certificate2 GetActiveCertificate()
    {
        lock (_sync)
        {
            return _activeCertificate;
        }
    }

    public void Start()
    {
        lock (_sync)
        {
            _configurationChangeSubscription = ChangeToken.OnChange(
                () => _configuration.GetReloadToken(),
                () => QueueCertificateRefresh("HttpsServerCertificateConfigChanged"));

            _retryTimer = new Timer(_ => Refresh("PeriodicRetry"), null, ConfiguredCertificateRetryInterval, ConfiguredCertificateRetryInterval);

            Refresh("Startup");
        }
    }

    public void QueueCertificateRefresh(string reason)
    {
        lock (_sync)
        {
            reason ??= "UnknownReason";
            _debounceTimer ??= new Timer(_ => Refresh(reason), null, Timeout.Infinite, Timeout.Infinite);
            _debounceTimer.Change(CertificateReloadDebounceMilliseconds, Timeout.Infinite);
        }
    }

    internal void RefreshNow(string reason)
    {
        Refresh(reason);
    }

    public void Dispose()
    {
        lock (_sync)
        {
            _configurationChangeSubscription?.Dispose();
            _debounceTimer?.Dispose();
            _retryTimer?.Dispose();

            if (_certificateFileWatcher is not null)
            {
                _certificateFileWatcher.Changed -= OnCertificateFileChanged;
                _certificateFileWatcher.Created -= OnCertificateFileChanged;
                _certificateFileWatcher.Deleted -= OnCertificateFileChanged;
                _certificateFileWatcher.Renamed -= OnCertificateFileRenamed;
                _certificateFileWatcher.Dispose();
                _certificateFileWatcher = null;
            }
        }
    }

    private void Refresh(string reason)
    {
        lock (_sync)
        {
            ServerCertificateSettings certificateConfiguration;
            try
            {
                certificateConfiguration = GetCertificateConfiguration();
                ConfigureCertificateFileWatcher(certificateConfiguration);
            }
            catch (Exception ex) when (ex is InvalidOperationException
                                       or FormatException
                                       or ArgumentException
                                       or NotSupportedException
                                       or SecurityException
                                       or IOException
                                       or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex,
                    "Unable to read or apply Https.ServerCertificate configuration. Continuing with the current in-memory HTTPS certificate.");
                return;
            }

            var isStartupOrChange = IsStartupOrChangeReason(reason);

            var loadResult = HttpsServerCertificateLoader.TryLoad(certificateConfiguration, _utcNowProvider());
            if (loadResult.IsSuccess)
            {
                var wasUnavailable = _isUnavailable;
                var wasServingLastKnownGood = _isServingLastKnownGood;
                var previousThumbprint = _activeCertificate?.Thumbprint;

                SetActiveCertificate(loadResult.Certificate);
                _isUnavailable = false;
                _isServingLastKnownGood = false;

                if (wasUnavailable)
                {
                    _logger.LogInformation(
                        "HTTPS listener recovered after certificate availability failure. Configured certificate for selection mode {SelectionMode} is now active.",
                        certificateConfiguration.SelectionMode);
                }

                if (wasServingLastKnownGood)
                {
                    _logger.LogInformation(
                        "Configured HTTPS certificate for selection mode {SelectionMode} was validated and activated, replacing last-known-good for new connections.",
                        certificateConfiguration.SelectionMode);
                }

                if (!string.Equals(previousThumbprint, loadResult.Certificate?.Thumbprint, StringComparison.InvariantCultureIgnoreCase))
                {
                    _logger.LogInformation(
                        "HTTPS certificate update applied for selection mode {SelectionMode}. Active certificate thumbprint is now {Thumbprint}.",
                        certificateConfiguration.SelectionMode,
                        loadResult.Certificate?.Thumbprint);
                }

                foreach (var warning in loadResult.Warnings)
                {
                    if (string.Equals(warning, "Expired", StringComparison.InvariantCulture) && !isStartupOrChange)
                    {
                        continue;
                    }

                    _logger.LogWarning("HTTPS certificate warning for selection mode {SelectionMode}: {WarningCheck}.", certificateConfiguration.SelectionMode, warning);
                }

                LogExpirationWarnings(loadResult.Certificate, _utcNowProvider());

                return;
            }

            _logger.LogWarning("HTTPS configured certificate is invalid. SelectionMode: {SelectionMode}. Failing check: {FailingCheck}.",
                certificateConfiguration.SelectionMode,
                loadResult.FailureCheck);

            if (IsLastKnownGoodUsable(certificateConfiguration))
            {
                _activeCertificate = _lastKnownGoodCertificate;
                _isServingLastKnownGood = true;
                _logger.LogWarning("Serving last-known-good HTTPS certificate for selection mode {SelectionMode}. Resolve configuration issues within appsettings.json and/or point to a replacement certificate in the Thumbprint or Path setting.",
                    certificateConfiguration.SelectionMode);
                _isUnavailable = false;
                LogExpirationWarnings(_lastKnownGoodCertificate, _utcNowProvider());
                return;
            }

            _activeCertificate = null;
            _isServingLastKnownGood = false;

            if (!_isUnavailable)
            {
                _logger.LogCritical(new EventId(5273743, "HttpsCertificateUnavailable"),
                    "No valid HTTPS certificate is available. Listener is fail-closed until a valid Https.ServerCertificate is configured.");
                _isUnavailable = true;
            }
        }
    }

    private bool IsLastKnownGoodUsable(ServerCertificateSettings configuration)
    {
        if (_lastKnownGoodCertificate is null)
        {
            return false;
        }

        try
        {
            var validationResult = HttpsServerCertificateValidator.Validate(configuration, _lastKnownGoodCertificate, _utcNowProvider());
            return validationResult.IsSuccess;
        }
        catch (Exception ex) when (ex is CryptographicException
                                   or ObjectDisposedException
                                   or InvalidOperationException)
        {
            _logger.LogWarning(ex,
                "Unable to validate last-known-good HTTPS certificate. Fallback certificate will not be used.");
            return false;
        }
    }

    private void SetActiveCertificate(X509Certificate2 certificate)
    {
        if (certificate is null)
        {
            return;
        }

        _activeCertificate = certificate;
        _lastKnownGoodCertificate = certificate;
    }

    private void LogExpirationWarnings(X509Certificate2 certificate, DateTime utcNow)
    {
        if (certificate is null)
        {
            return;
        }

        var remainingTime = certificate.NotAfter.ToUniversalTime() - utcNow;
        if (remainingTime <= TimeSpan.Zero)
        {
            return;
        }

        var daysUntilExpiry = remainingTime.Days;
        var hoursUntilExpiry = remainingTime.Hours;

        int? currentThreshold = null;
        foreach (var threshold in ExpirationWarningThresholdDays)
        {
            if (daysUntilExpiry > threshold)
            {
                continue;
            }

            currentThreshold = threshold;
        }

        if (currentThreshold is null)
        {
            return;
        }

        var warningKey = $"{certificate.Thumbprint}:{currentThreshold.Value}";
        if (_expirationWarningsLogged.Contains(warningKey))
        {
            return;
        }

        _logger.LogWarning(
            "Certificate role AdapterEndpointCertificate expires in {DaysUntilExpiry} day(s) and {HoursUntilExpiry} hour(s) on {ExpirationDate} (threshold {ThresholdDays} days).",
            daysUntilExpiry,
            hoursUntilExpiry,
            certificate.NotAfter,
            currentThreshold.Value);

        _expirationWarningsLogged.Add(warningKey);
    }

    private static bool IsStartupOrChangeReason(string reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            return false;
        }

        return string.Equals(reason, "Startup", StringComparison.InvariantCulture)
               || reason.StartsWith("HttpsServerCertificate", StringComparison.InvariantCulture);
    }

    private ServerCertificateSettings GetCertificateConfiguration()
    {
        var defaultConfiguration = new ServerCertificateSettings();

        var selectionMode = defaultConfiguration.SelectionMode;
        var selectionModeValue = _configuration.GetValue<string>(ConfigurationConstants.HttpsServerCertificateSelectionModeKey);
        if (!TryParseDefinedEnum(selectionModeValue, defaultConfiguration.SelectionMode, out selectionMode))
        {
            _logger.LogWarning(
                "Invalid HTTPS certificate selection mode value '{SelectionModeValue}' configured at {SelectionModeKey}. Falling back to default selection mode {DefaultSelectionMode}.",
                selectionModeValue,
                ConfigurationConstants.HttpsServerCertificateSelectionModeKey,
                defaultConfiguration.SelectionMode);
        }

        var validationMode = defaultConfiguration.ValidationMode;
        var validationModeValue = _configuration.GetValue<string>(ConfigurationConstants.HttpsServerCertificateValidationModeKey);
        if (!TryParseDefinedEnum(validationModeValue, defaultConfiguration.ValidationMode, out validationMode))
        {
            _logger.LogWarning(
                "Invalid HTTPS certificate validation mode value '{ValidationModeValue}' configured at {ValidationModeKey}. Falling back to default validation mode {DefaultValidationMode}.",
                validationModeValue,
                ConfigurationConstants.HttpsServerCertificateValidationModeKey,
                defaultConfiguration.ValidationMode);
        }

        var storeName = defaultConfiguration.StoreName;
        var storeNameValue = _configuration.GetValue<string>(ConfigurationConstants.HttpsServerCertificateStoreNameKey);
        if (!TryParseDefinedEnum(storeNameValue, defaultConfiguration.StoreName, out storeName))
        {
            _logger.LogWarning(
                "Invalid HTTPS certificate store name value '{StoreNameValue}' configured at {StoreNameKey}. Falling back to default store name {DefaultStoreName}.",
                storeNameValue,
                ConfigurationConstants.HttpsServerCertificateStoreNameKey,
                defaultConfiguration.StoreName);
        }

        var storeLocation = defaultConfiguration.StoreLocation;
        var storeLocationValue = _configuration.GetValue<string>(ConfigurationConstants.HttpsServerCertificateStoreLocationKey);
        if (!TryParseDefinedEnum(storeLocationValue, defaultConfiguration.StoreLocation, out storeLocation))
        {
            _logger.LogWarning(
                "Invalid HTTPS certificate store location value '{StoreLocationValue}' configured at {StoreLocationKey}. Falling back to default store location {DefaultStoreLocation}.",
                storeLocationValue,
                ConfigurationConstants.HttpsServerCertificateStoreLocationKey,
                defaultConfiguration.StoreLocation);
        }

        return new ServerCertificateSettings
        {
            SelectionMode = selectionMode,
            Thumbprint = _configuration.GetValue<string>(ConfigurationConstants.HttpsServerCertificateThumbprintKey),
            Path = _configuration.GetValue<string>(ConfigurationConstants.HttpsServerCertificatePathKey),
            KeyPath = _configuration.GetValue<string>(ConfigurationConstants.HttpsServerCertificateKeyPathKey),
            StoreName = storeName,
            StoreLocation = storeLocation,
            ValidationMode = validationMode,
        };
    }

    private static bool TryParseDefinedEnum<TEnum>(string value, TEnum defaultValue, out TEnum result)
        where TEnum : struct, Enum
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            result = defaultValue;
            return true;
        }

        if (Enum.TryParse(value, ignoreCase: true, out TEnum parsed)
            && Enum.IsDefined(typeof(TEnum), parsed))
        {
            result = parsed;
            return true;
        }

        result = defaultValue;
        return false;
    }

    private void ConfigureCertificateFileWatcher(ServerCertificateSettings configuration)
    {
        if (configuration.SelectionMode != CertificateSelectionMode.Path
            || string.IsNullOrWhiteSpace(configuration.Path))
        {
            DisposeCertificateWatcher();
            return;
        }

        string fullPath;
        string directory;
        string fileName;
        try
        {
            fullPath = Path.GetFullPath(configuration.Path);
            directory = Path.GetDirectoryName(fullPath);
            fileName = Path.GetFileName(fullPath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or SecurityException or IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex,
                "Unable to watch HTTPS certificate file path '{CertificatePath}'. File watch disabled until configuration is corrected.",
                configuration.Path);
            DisposeCertificateWatcher();
            return;
        }

        if (string.IsNullOrWhiteSpace(directory) || string.IsNullOrWhiteSpace(fileName))
        {
            DisposeCertificateWatcher();
            return;
        }

        if (_certificateFileWatcher is not null
            && string.Equals(_certificateFileWatcher.Path, directory, StringComparison.InvariantCultureIgnoreCase)
            && string.Equals(_certificateFileWatcher.Filter, fileName, StringComparison.InvariantCultureIgnoreCase))
        {
            return;
        }

        DisposeCertificateWatcher();

        _certificateFileWatcher = new FileSystemWatcher(directory, fileName)
        {
            NotifyFilter = NotifyFilters.CreationTime | NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
            EnableRaisingEvents = true,
        };

        _certificateFileWatcher.Changed += OnCertificateFileChanged;
        _certificateFileWatcher.Created += OnCertificateFileChanged;
        _certificateFileWatcher.Deleted += OnCertificateFileChanged;
        _certificateFileWatcher.Renamed += OnCertificateFileRenamed;
    }

    private void DisposeCertificateWatcher()
    {
        if (_certificateFileWatcher is null)
        {
            return;
        }

        _certificateFileWatcher.Changed -= OnCertificateFileChanged;
        _certificateFileWatcher.Created -= OnCertificateFileChanged;
        _certificateFileWatcher.Deleted -= OnCertificateFileChanged;
        _certificateFileWatcher.Renamed -= OnCertificateFileRenamed;
        _certificateFileWatcher.Dispose();
        _certificateFileWatcher = null;
    }

    private void OnCertificateFileChanged(object sender, FileSystemEventArgs e)
    {
        QueueCertificateRefresh("HttpsServerCertificateFileChanged");
    }

    private void OnCertificateFileRenamed(object sender, RenamedEventArgs e)
    {
        QueueCertificateRefresh("HttpsServerCertificateFileRenamed");
    }
}
