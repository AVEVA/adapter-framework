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
using System.Linq;
using System.Net.Security;
using System.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using AdapterFramework.Data.Framework.Host.Configuration;
using AdapterFramework.Data.Framework.Host.Helpers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;

namespace AdapterFramework.Data.Framework.Host.Https;

internal sealed class HttpsServerCertificateRuntimeState : IDisposable
{
    private const int CertificateReloadDebounceMilliseconds = 5000;
    private static readonly TimeSpan ConfiguredCertificateRetryInterval = TimeSpan.FromHours(24);
    private static readonly TimeSpan CertificateRetirementGracePeriod = TimeSpan.FromMinutes(5);
    private static readonly int[] ExpirationWarningThresholdDays = [30, 14, 7, 1];

    private readonly object _sync = new();
    private readonly IConfiguration _configuration;
    private readonly HostNameSet _hostNames;
    private readonly ILogger _systemLogger;
    private readonly Func<DateTime> _utcNowProvider;
    private readonly TimeSpan? _configuredCertificateRetryInterval;
    private readonly TimeSpan? _certificateRetirementGracePeriod;
    private readonly HashSet<string> _expirationWarningsLogged = new(StringComparer.InvariantCultureIgnoreCase);
    private readonly List<FileSystemWatcher> _certificateFileWatchers = [];
    private readonly List<CertificateGeneration> _retiredCertificates = [];

    private IDisposable _configurationChangeSubscription;
    private Timer _debounceTimer;
    private Timer _retryTimer;
    private volatile CertificateGeneration _activeGeneration;
    private CertificateGeneration _lastKnownGoodGeneration;
    private CertificateConfigurationSnapshot _configurationSnapshot;
    private string _pendingRefreshReason;
    private string _lastFailureCheck;
    private bool _isUnavailable;
    private bool _isServingLastKnownGood;
    private bool _started;
    private bool _disposed;
    private bool _commandLineOverridesSelectionMode;

    public HttpsServerCertificateRuntimeState(
        IConfiguration configuration,
        HostNameSet hostNames,
        ILogger systemLogger,
        Func<DateTime> utcNowProvider = null,
        TimeSpan? configuredCertificateRetryInterval = null,
        TimeSpan? certificateRetirementGracePeriod = null,
        bool commandLineOverridesSelectionMode = false)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(hostNames);
        ArgumentNullException.ThrowIfNull(systemLogger);

        _configuration = configuration;
        _hostNames = hostNames;
        _systemLogger = systemLogger;
        _utcNowProvider = utcNowProvider ?? (() => DateTime.UtcNow);
        _configuredCertificateRetryInterval = configuredCertificateRetryInterval ?? ConfiguredCertificateRetryInterval;
        _certificateRetirementGracePeriod = certificateRetirementGracePeriod ?? CertificateRetirementGracePeriod;
        _commandLineOverridesSelectionMode = commandLineOverridesSelectionMode;
    }

    public X509Certificate2 GetActiveCertificate() => _activeGeneration?.Certificate.Leaf;

    public SslStreamCertificateContext GetActiveContext() => _activeGeneration?.Context;

    public void Start()
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_started)
            {
                return;
            }

            _configurationSnapshot = ReadConfigurationSnapshot();
            if (!RefreshLocked("Startup"))
            {
                DisposeCertificateWatchers();
                throw new HostInitializationException(
                    "Failed to load the HTTPS server certificate.",
                    new InvalidOperationException(_lastFailureCheck ?? "No usable certificate is configured."));
            }

            _configurationChangeSubscription = ChangeToken.OnChange(
                () => _configuration.GetReloadToken(),
                OnConfigurationChanged);
            _retryTimer = new Timer(_ => RefreshFromTimer("PeriodicRetry"), null, _configuredCertificateRetryInterval.Value, _configuredCertificateRetryInterval.Value);
            _started = true;
        }
    }

    public void QueueCertificateRefresh(string reason)
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _pendingRefreshReason = reason ?? "UnknownReason";
            _debounceTimer ??= new Timer(OnDebounceTimer, null, Timeout.Infinite, Timeout.Infinite);
            _debounceTimer.Change(CertificateReloadDebounceMilliseconds, Timeout.Infinite);
        }
    }

    internal void RefreshNow(string reason)
    {
        lock (_sync)
        {
            if (!_disposed)
            {
                RefreshLocked(reason);
            }
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _configurationChangeSubscription?.Dispose();
            _debounceTimer?.Dispose();
            _retryTimer?.Dispose();
            DisposeCertificateWatchers();

            _activeGeneration?.Dispose();
            _lastKnownGoodGeneration?.Dispose();
            foreach (var generation in _retiredCertificates)
            {
                generation.Dispose();
            }

            _retiredCertificates.Clear();
            _activeGeneration = null;
            _lastKnownGoodGeneration = null;
        }
    }

    private void OnConfigurationChanged()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            var newSnapshot = ReadConfigurationSnapshot();
            if (_configurationSnapshot == newSnapshot)
            {
                return;
            }

            _configurationSnapshot = newSnapshot;

            if (_activeGeneration is null || IsRelevantChange(_activeGeneration, newSnapshot))
            {
                QueueCertificateRefresh("HttpsServerCertificateConfigChanged");
            }                
        }
    }

    private void OnDebounceTimer(object state)
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            var reason = _pendingRefreshReason ?? "UnknownReason";
            _pendingRefreshReason = null;
            RefreshLocked(reason);
        }
    }

    private void RefreshFromTimer(string reason)
    {
        lock (_sync)
        {
            if (!_disposed)
            {
                RefreshLocked(reason);
            }
        }
    }

    private bool RefreshLocked(string reason)
    {
        if (_disposed)
        {
            return false;
        }

        ServerCertificateSettings certificateConfiguration;
        try
        {
            certificateConfiguration = GetCertificateConfiguration();
        }
        catch (Exception ex) when (ex is InvalidOperationException
                                   or FormatException
                                   or ArgumentException
                                   or NotSupportedException
                                   or SecurityException
                                   or IOException
                                   or UnauthorizedAccessException)
        {
            _lastFailureCheck = ex.Message;
            _systemLogger.LogWarning(ex,
                "Unable to read Https.ServerCertificate configuration. Certificate selection and validation settings must be corrected.");
            FailClosed(FormatSelector(null), _lastFailureCheck);
            return false;
        }

        var reusableStoreCertificate = _lastKnownGoodGeneration?.MatchesStoreSelector(certificateConfiguration) == true
            ? _lastKnownGoodGeneration.Certificate
            : null;
        var loadResult = HttpsServerCertificateLoader.TryLoad(
            certificateConfiguration,
            _hostNames,
            _systemLogger,
            reusableStoreCertificate);
        ConfigureCertificateFileWatchers(certificateConfiguration);

        if (loadResult.IsSuccess)
        {
            var reusesLastKnownGood = ReferenceEquals(loadResult.ResolvedCertificate, reusableStoreCertificate)
                                      && reusableStoreCertificate is not null;
            CertificateGeneration createdGeneration = null;
            try
            {
                if (!reusesLastKnownGood)
                {
                    createdGeneration = new CertificateGeneration(loadResult.ResolvedCertificate, certificateConfiguration);
                }
            }
            catch (Exception ex) when (ex is CryptographicException or InvalidOperationException or ArgumentException)
            {
                createdGeneration?.Dispose();
                loadResult.ResolvedCertificate?.Dispose();
                _lastFailureCheck = $"CertificateContextCreationFailed: {ex.Message}";
                _systemLogger.LogWarning(ex, "Unable to create the HTTPS certificate context.");
                return FailWithLastKnownGood(certificateConfiguration, _lastFailureCheck);
            }

            var activatedGeneration = reusesLastKnownGood ? _lastKnownGoodGeneration : createdGeneration;
            var oldActiveGeneration = _activeGeneration;
            var oldLastKnownGoodGeneration = _lastKnownGoodGeneration;
            var wasUnavailable = _isUnavailable;
            var wasServingLastKnownGood = _isServingLastKnownGood;
            var previousThumbprint = oldActiveGeneration?.Certificate.Leaf.Thumbprint;
            _activeGeneration = activatedGeneration;
            _lastKnownGoodGeneration = activatedGeneration;
            createdGeneration = null;

            _lastFailureCheck = null;
            _isUnavailable = false;
            _isServingLastKnownGood = false;

            LogActiveCertificate(activatedGeneration.Certificate.Leaf);

            if (wasUnavailable)
            {
                _systemLogger.LogInformation(
                    "HTTPS listener recovered after certificate availability failure. Configured certificate for selection mode {SelectionMode} is now active.",
                    certificateConfiguration.SelectionMode);
            }

            if (wasServingLastKnownGood)
            {
                _systemLogger.LogInformation(
                    "Configured HTTPS certificate for selection mode {SelectionMode} was validated and activated, replacing last-known-good for new connections.",
                    certificateConfiguration.SelectionMode);
            }

            if (!string.Equals(previousThumbprint, activatedGeneration.Certificate.Leaf.Thumbprint, StringComparison.InvariantCultureIgnoreCase)
                && previousThumbprint != null)
            {
                _systemLogger.LogInformation(
                    "HTTPS certificate update applied for selection mode {SelectionMode}. Active certificate thumbprint is now {Thumbprint}.",
                    certificateConfiguration.SelectionMode,
                    activatedGeneration.Certificate.Leaf.Thumbprint);
            }

            foreach (var warning in loadResult.Warnings)
            {
                if (!IsStartupOrChangeReason(reason) && string.Equals(previousThumbprint, activatedGeneration.Certificate.Leaf.Thumbprint, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                _systemLogger.LogWarning(
                    "HTTPS certificate warning for selection mode {SelectionMode}, selector {CertificateSelector}, thumbprint {Thumbprint}, NotAfter {NotAfter}: {WarningCheck}.",
                    certificateConfiguration.SelectionMode,
                    FormatSelector(certificateConfiguration),
                    activatedGeneration.Certificate.Leaf.Thumbprint,
                    activatedGeneration.Certificate.Leaf.NotAfter.ToUniversalTime(),
                    warning.TrimEnd('.'));
            }

            LogExpirationWarnings(activatedGeneration.Certificate.Leaf, _utcNowProvider());

            if (oldActiveGeneration is not null && !ReferenceEquals(oldActiveGeneration, activatedGeneration))
            {
                RetireCertificate(oldActiveGeneration);
            }

            if (oldLastKnownGoodGeneration is not null
                && !ReferenceEquals(oldLastKnownGoodGeneration, activatedGeneration)
                && !ReferenceEquals(oldLastKnownGoodGeneration, oldActiveGeneration))
            {
                RetireCertificate(oldLastKnownGoodGeneration);
            }

            return true;
        }

        _lastFailureCheck = loadResult.FailureCheck ?? "CertificateValidationFailed";
        _systemLogger.LogWarning(
            "HTTPS configured certificate is invalid. SelectionMode: {SelectionMode}. Selector: {CertificateSelector}. Failing check: {FailingCheck}.",
            certificateConfiguration.SelectionMode,
            FormatSelector(certificateConfiguration),
            _lastFailureCheck.TrimEnd('.'));

        return FailWithLastKnownGood(certificateConfiguration, _lastFailureCheck);
    }

    private bool FailWithLastKnownGood(ServerCertificateSettings configuration, string failureCheck)
    {
        if (IsLastKnownGoodUsable(configuration, out var lastKnownGoodFailure))
        {
            _activeGeneration = _lastKnownGoodGeneration;
            _isServingLastKnownGood = true;
            _isUnavailable = false;
            _systemLogger.LogWarning(
                "Serving last-known-good HTTPS certificate {Thumbprint} because selector {CertificateSelector} failed: {FailingCheck}. Repair the selector before restarting; a restart with no usable configured certificate will fail closed. For Store mode, update the configured thumbprint with the certificate thumbprint update script.",
                _lastKnownGoodGeneration.Certificate.Leaf.Thumbprint,
                FormatSelector(configuration),
                failureCheck.TrimEnd('.'));
            LogExpirationWarnings(_lastKnownGoodGeneration.Certificate.Leaf, _utcNowProvider());
            return true;
        }

        if (lastKnownGoodFailure is not null)
        {
            _systemLogger.LogWarning(
                "Last-known-good HTTPS certificate {Thumbprint} was rejected: {FailingCheck}.",
                _lastKnownGoodGeneration?.Certificate.Leaf.Thumbprint,
                lastKnownGoodFailure.TrimEnd('.'));
        }

        var failureDetails = lastKnownGoodFailure is null
            ? failureCheck
            : $"{failureCheck}; LastKnownGoodRejected: {lastKnownGoodFailure}";
        return FailClosed(FormatSelector(configuration), failureDetails);
    }

    private bool IsLastKnownGoodUsable(ServerCertificateSettings configuration, out string failureCheck)
    {
        failureCheck = null;
        if (_lastKnownGoodGeneration is null)
        {   
            return false;
        }

        try
        {
            var validationResult = HttpsServerCertificateValidator.Validate(
                configuration,
                _lastKnownGoodGeneration.Certificate,
                _hostNames);
            failureCheck = validationResult.FailureCheck;
            return validationResult.IsSuccess;
        }
        catch (Exception ex) when (ex is CryptographicException or ObjectDisposedException or InvalidOperationException)
        {
            failureCheck = $"{ex.GetType().Name}: {ex.Message}";
            _systemLogger.LogWarning(ex,
                "Unable to validate last-known-good HTTPS certificate. Fallback certificate will not be used.");
            return false;
        }
    }

    private bool FailClosed(string selector, string failureCheck)
    {
        _activeGeneration = null;
        _isServingLastKnownGood = false;
        if (!_isUnavailable)
        {
            _systemLogger.LogCritical(
                "HttpsCertificateUnavailable: No valid HTTPS certificate is available. Selector: {CertificateSelector}. Failing check: {FailingCheck}. The listener is fail-closed. Repair the certificate selector first. For Store mode, update the configured thumbprint with your deployment's certificate thumbprint update script.",
                selector,
                failureCheck.TrimEnd('.'));
            _isUnavailable = true;
        }

        return false;
    }

    private void RetireCertificate(CertificateGeneration generation)
    {
        if (_retiredCertificates.Contains(generation))
        {
            return;
        }

        _retiredCertificates.Add(generation);
        generation.ScheduleRetirement(_certificateRetirementGracePeriod.Value, retired =>
        {
            lock (_sync)
            {
                _retiredCertificates.Remove(retired);
                retired.Dispose();
            }
        });
    }

    private void LogActiveCertificate(X509Certificate2 certificate)
    {
        var sanExtension = certificate.Extensions.OfType<X509SubjectAlternativeNameExtension>().FirstOrDefault();
        var dnsNames = sanExtension?.EnumerateDnsNames() ?? [];
        _systemLogger.LogInformation(
            "Server certificate loaded successfully. Subject: {Subject}, SAN: {SANDnsNames}, Thumbprint: {Thumbprint}, NotBefore: {NotBefore}, NotAfter: {NotAfter}",
            certificate.Subject,
            string.Join(", ", dnsNames),
            certificate.Thumbprint,
            certificate.NotBefore,
            certificate.NotAfter);
    }

    private void LogExpirationWarnings(X509Certificate2 certificate, DateTime utcNow)
    {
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
            if (daysUntilExpiry <= threshold)
            {
                currentThreshold = threshold;
            }
        }

        if (currentThreshold is null)
        {
            return;
        }

        var warningKey = $"{certificate.Thumbprint}:{currentThreshold.Value}";
        if (!_expirationWarningsLogged.Add(warningKey))
        {
            return;
        }

        _systemLogger.LogWarning(
            "Certificate role AdapterEndpointCertificate (thumbprint {Thumbprint}) expires in {DaysUntilExpiry} day(s) and {HoursUntilExpiry} hour(s) on {ExpirationDateUtc:O} (threshold {ThresholdDays} days).",
            certificate.Thumbprint,
            daysUntilExpiry,
            hoursUntilExpiry,
            certificate.NotAfter.ToUniversalTime(),
            currentThreshold.Value);
    }

    private static bool IsStartupOrChangeReason(string reason)
    {
        return string.Equals(reason, "Startup", StringComparison.InvariantCulture)
               || (!string.IsNullOrWhiteSpace(reason)
                   && reason.StartsWith("HttpsServerCertificate", StringComparison.InvariantCulture));
    }

    private ServerCertificateSettings GetCertificateConfiguration()
    {
        return EdgeSystemHelper.GetServerCertificateSettings(_configuration) 
               ?? throw new InvalidOperationException($"{ConfigurationConstants.HttpsServerCertificateSection} is not configured.");
    }

    private CertificateConfigurationSnapshot ReadConfigurationSnapshot()
    {
        return new CertificateConfigurationSnapshot(
            _configuration[ConfigurationConstants.ServerCertificateSelectionModeKey],
            _configuration[ConfigurationConstants.ServerCertificateThumbprintKey],
            _configuration[ConfigurationConstants.ServerCertificatePathKey],
            _configuration[ConfigurationConstants.ServerCertificateKeyPathKey],
            _configuration[ConfigurationConstants.ServerCertificateStoreNameKey],
            _configuration[ConfigurationConstants.ServerCertificateStoreLocationKey],
            _configuration[ConfigurationConstants.ServerCertificateValidationModeKey]);
    }

    private string FormatSelector(ServerCertificateSettings configuration)
    {
        if (configuration is null)
        {
            return "unavailable (ServerCertificate configuration is missing or invalid)";
        }

        return configuration.SelectionMode == CertificateSelectionMode.Store
            ? $"Thumbprint '{configuration.Thumbprint}'" + (_commandLineOverridesSelectionMode ? " from command line" : null)
            : $"Path '{configuration.Path}', key path '{configuration.KeyPath}'" + (_commandLineOverridesSelectionMode ? " from command line" : null);
    }

    private void ConfigureCertificateFileWatchers(ServerCertificateSettings configuration)
    {
        DisposeCertificateWatchers();
        if (configuration.SelectionMode != CertificateSelectionMode.Path)
        {
            return;
        }

        var watchSpecs = new List<CertificateWatchSpecification>();
        AddCertificateWatchSpec(configuration.Path, watchSpecs);
        AddCertificateWatchSpec(configuration.KeyPath, watchSpecs);

        foreach (var watchSpec in watchSpecs)
        {
            var directory = watchSpec.Directory;
            var filter = watchSpec.Filter;
            try
            {
                var watcher = new FileSystemWatcher(directory, filter)
                {
                    NotifyFilter = NotifyFilters.CreationTime | NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
                };
                watcher.Changed += OnCertificateFileChanged;
                watcher.Created += OnCertificateFileChanged;
                watcher.Deleted += OnCertificateFileChanged;
                watcher.Renamed += OnCertificateFileRenamed;
                watcher.Error += OnCertificateWatcherError;
                watcher.EnableRaisingEvents = true;
                _certificateFileWatchers.Add(watcher);
            }
            catch (Exception ex) when (ex is ArgumentException
                                       or IOException
                                       or NotSupportedException
                                       or SecurityException
                                       or UnauthorizedAccessException)
            {
                _systemLogger.LogWarning(ex,
                    "Unable to watch HTTPS certificate path under '{Directory}' with filter '{Filter}'. Certificate loading continues; file changes may not be observed.",
                    directory,
                    filter);
            }
        }
    }

    private void AddCertificateWatchSpec(string certificatePath, List<CertificateWatchSpecification> watchSpecs)
    {
        if (string.IsNullOrWhiteSpace(certificatePath))
        {
            return;
        }

        try
        {
            var fullPath = Path.GetFullPath(certificatePath);
            var targetDirectory = Path.GetDirectoryName(fullPath);
            var filter = Path.GetFileName(fullPath);
            if (string.IsNullOrWhiteSpace(targetDirectory) || string.IsNullOrWhiteSpace(filter))
            {
                return;
            }

            while (!Directory.Exists(targetDirectory))
            {
                var parentDirectory = Path.GetDirectoryName(targetDirectory);
                var missingDirectoryName = Path.GetFileName(targetDirectory);
                if (string.IsNullOrWhiteSpace(parentDirectory) || string.IsNullOrWhiteSpace(missingDirectoryName))
                {
                    _systemLogger.LogWarning(
                        "Unable to watch HTTPS certificate path '{CertificatePath}' because its directory does not exist.",
                        certificatePath);
                    return;
                }

                filter = missingDirectoryName;
                targetDirectory = parentDirectory;
            }

            if (!watchSpecs.Any(spec =>
                    string.Equals(spec.Directory, targetDirectory, GetPathComparison())
                    && string.Equals(spec.Filter, filter, GetPathComparison())))
            {
                watchSpecs.Add(new CertificateWatchSpecification(targetDirectory, filter));
            }
        }

        catch (Exception ex) when (ex is ArgumentException
                                   or IOException
                                   or NotSupportedException
                                   or SecurityException
                                   or UnauthorizedAccessException)
        {
            _systemLogger.LogWarning(ex,
                "Unable to configure a watcher for HTTPS certificate path '{CertificatePath}'.",
                certificatePath);
        }
    }

    private static StringComparison GetPathComparison()
    {
        return OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    }

    private bool IsRelevantChange(CertificateGeneration activeGeneration, CertificateConfigurationSnapshot newSnapshot)
    {
        if (!StartupArgumentsParser.TryParseEnumName<CertificateSelectionMode>(newSnapshot.SelectionMode, out var newSnapshotSelectionMode, out string selctionModeErrorMessage))
        {
            _systemLogger.LogWarning("Certificate selection mode must be either 'Store' or 'Path'. {SelctionModeErrorMessage}", selctionModeErrorMessage);
            return false;
        }

        if (!StartupArgumentsParser.TryParseEnumName<CertificateValidationMode>(newSnapshot.ValidationMode, out var newSnapshotValidationMode, out string validationModeErrorMessage))
        {
            _systemLogger.LogWarning("Certificate validation mode must be either 'AllowExpiredAndRevoked' or 'Strict'. {ValidationModeErrorMessage}", validationModeErrorMessage);
            return false;
        }

        if (_commandLineOverridesSelectionMode && activeGeneration.ValidationMode == newSnapshotValidationMode)
        {
            return false;
        }
        else if (activeGeneration.SelectionMode != newSnapshotSelectionMode)
        {
            return true;
        }
        else if (activeGeneration.ValidationMode != newSnapshotValidationMode)
        {
            return true;
        }
        else if (activeGeneration.SelectionMode == CertificateSelectionMode.Store)
        {
            if (!ServerCertificateProvider.NormalizeThumbprint(newSnapshot.Thumbprint, out var normalizedThumbprint, out var thumbprintErrorMessage))
            {
                _systemLogger.LogWarning("Invalid thumbprint '{Thumbprint}'. {ThumbprintErrorMessage}", newSnapshot.Thumbprint, thumbprintErrorMessage);
                return false;
            }

            if (activeGeneration.Thumbprint != normalizedThumbprint)
            {
                return true;
            }
        }
        else if (activeGeneration.SelectionMode == CertificateSelectionMode.Path
                 && (!string.Equals(activeGeneration.CertPath, newSnapshot.Path)
                     || !string.Equals(activeGeneration.KeyPath, newSnapshot.KeyPath)))
        {
            return true;
        }

        return false;
    }

    private void DisposeCertificateWatchers()
    {
        foreach (var watcher in _certificateFileWatchers)
        {
            watcher.Changed -= OnCertificateFileChanged;
            watcher.Created -= OnCertificateFileChanged;
            watcher.Deleted -= OnCertificateFileChanged;
            watcher.Renamed -= OnCertificateFileRenamed;
            watcher.Error -= OnCertificateWatcherError;
            watcher.Dispose();
        }

        _certificateFileWatchers.Clear();
    }

    private void OnCertificateFileChanged(object sender, FileSystemEventArgs e)
    {
        QueueCertificateRefresh("HttpsServerCertificateFileChanged");
    }

    private void OnCertificateFileRenamed(object sender, RenamedEventArgs e)
    {
        QueueCertificateRefresh("HttpsServerCertificateFileRenamed");
    }

    private void OnCertificateWatcherError(object sender, ErrorEventArgs e)
    {
        _systemLogger.LogWarning(e.GetException(),
            "HTTPS certificate file watcher failed. Re-creating it and refreshing the certificate.");
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            DisposeCertificateWatchers();
        }
        QueueCertificateRefresh("HttpsServerCertificateWatcherError");
    }

    private sealed record CertificateConfigurationSnapshot(
        string SelectionMode,
        string Thumbprint,
        string Path,
        string KeyPath,
        string StoreName,
        string StoreLocation,
        string ValidationMode);

    private sealed record CertificateWatchSpecification(string Directory, string Filter);

    private sealed class CertificateGeneration : IDisposable
    {
        private Timer _retirementTimer;
        private bool _disposed;

        public CertificateGeneration(ResolvedServerCertificate certificate, ServerCertificateSettings settings)
        {
            Certificate = certificate ?? throw new ArgumentNullException(nameof(certificate));
            Context = SslStreamCertificateContext.Create(certificate.Leaf, certificate.Intermediates, offline: true);
            SelectionMode = settings.SelectionMode;
            Thumbprint = ServerCertificateProvider.NormalizeThumbprint(settings.Thumbprint, out var normalizedThumbprint, out var errorMessage) ? normalizedThumbprint : null;
            ValidationMode = settings.ValidationMode;
            CertPath = settings.Path;
            KeyPath = settings.KeyPath;
        }

        public ResolvedServerCertificate Certificate { get; }

        public SslStreamCertificateContext Context { get; }

        internal CertificateSelectionMode SelectionMode { get; }

        internal CertificateValidationMode ValidationMode { get; }

        internal string Thumbprint { get; }

        internal string CertPath { get; }

        internal string KeyPath { get; }

        public bool MatchesStoreSelector(ServerCertificateSettings settings)
        {
            return settings.SelectionMode == CertificateSelectionMode.Store
                   && SelectionMode == CertificateSelectionMode.Store
                   && string.Equals(Thumbprint, ServerCertificateProvider.NormalizeThumbprint(settings.Thumbprint, out var normalizedThumbprint, out var errorMessage) ? normalizedThumbprint : null, StringComparison.Ordinal);
        }

        public void ScheduleRetirement(TimeSpan delay, Action<CertificateGeneration> callback)
        {
            _retirementTimer = new Timer(_ => callback(this), null, delay, Timeout.InfiniteTimeSpan);
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _retirementTimer?.Dispose();
            Certificate.Dispose();
        }
    }
}
