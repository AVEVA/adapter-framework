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
    private readonly HashSet<string> _expirationWarningsLogged = new(StringComparer.InvariantCultureIgnoreCase);

    public HttpsServerCertificateRuntimeState(
        IConfiguration configuration,
        ILogger logger,
        Func<DateTime> utcNowProvider = null)
    {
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
            var certificateConfiguration = GetCertificateConfiguration();
            var isStartupOrChange = IsStartupOrChangeReason(reason);
            ConfigureCertificateFileWatcher(certificateConfiguration);

            var loadResult = HttpsServerCertificateLoader.TryLoad(certificateConfiguration, _utcNowProvider());
            if (loadResult.IsSuccess)
            {
                SetActiveCertificate(loadResult.Certificate);
                _isUnavailable = false;

                foreach (var warning in loadResult.Warnings)
                {
                    if (string.Equals(warning, "Expired", StringComparison.InvariantCulture) && !isStartupOrChange)
                    {
                        continue;
                    }

                    _logger.LogWarning("HTTPS certificate warning for selector {Selector}: {WarningCheck}.", certificateConfiguration.Selector, warning);
                }

                LogExpirationWarnings(loadResult.Certificate, _utcNowProvider());

                return;
            }

            _logger.LogWarning("HTTPS configured certificate is invalid. Selector: {Selector}. Failing check: {FailingCheck}.",
                certificateConfiguration.Selector,
                loadResult.FailureCheck);

            if (IsLastKnownGoodUsable(certificateConfiguration))
            {
                _activeCertificate = _lastKnownGoodCertificate;
                _logger.LogWarning("Serving last-known-good HTTPS certificate for selector {Selector}. Update ApplicationSettings:Https:ServerCertificate:Thumbprint in appsettings.json to point to the replacement certificate.",
                    certificateConfiguration.Selector);
                _isUnavailable = false;
                LogExpirationWarnings(_lastKnownGoodCertificate, _utcNowProvider());
                return;
            }

            _activeCertificate = null;

            if (!_isUnavailable)
            {
                _logger.LogCritical(new EventId(5273743, "HttpsCertificateUnavailable"),
                    "No valid HTTPS certificate is available. Listener is fail-closed until a valid Https.ServerCertificate is configured.");
                _isUnavailable = true;
            }
        }
    }

    private bool IsLastKnownGoodUsable(HttpsServerCertificateConfiguration configuration)
    {
        if (_lastKnownGoodCertificate is null)
        {
            return false;
        }

        var validationResult = HttpsServerCertificateValidator.Validate(configuration, _lastKnownGoodCertificate, _utcNowProvider());
        return validationResult.IsSuccess;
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

        var daysUntilExpiry = (int)Math.Floor(remainingTime.TotalDays);
        var hoursUntilExpiry = (int)Math.Floor(remainingTime.TotalHours);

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
            "Certificate role AdapterEndpointCertificate expires in {DaysUntilExpiry} day(s) ({HoursUntilExpiry} hour(s)) on {ExpirationDate} (threshold {ThresholdDays} days).",
            daysUntilExpiry,
            hoursUntilExpiry,
            certificate.NotAfter,
            currentThreshold.Value);

        _expirationWarningsLogged.Add(warningKey);
    }

    private static bool IsStartupOrChangeReason(string reason)
    {
        return string.Equals(reason, "Startup", StringComparison.InvariantCulture)
               || reason.StartsWith("HttpsServerCertificate", StringComparison.InvariantCulture);
    }

    private HttpsServerCertificateConfiguration GetCertificateConfiguration()
    {
        return _configuration.GetSection(ConfigurationConstants.HttpsServerCertificateSection).Get<HttpsServerCertificateConfiguration>()
               ?? new HttpsServerCertificateConfiguration();
    }

    private void ConfigureCertificateFileWatcher(HttpsServerCertificateConfiguration configuration)
    {
        if (configuration.Selector != HttpsCertificateSelector.FilePath
            || string.IsNullOrWhiteSpace(configuration.Path))
        {
            DisposeCertificateWatcher();
            return;
        }

        var fullPath = Path.GetFullPath(configuration.Path);
        var directory = Path.GetDirectoryName(fullPath);
        var fileName = Path.GetFileName(fullPath);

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
