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
using System.Security;
using System.Security.Cryptography;
using AdapterFramework.Data.Framework.Host.Configuration;
using AdapterFramework.Data.Framework.Host.Helpers;
using Microsoft.Extensions.Logging;

namespace AdapterFramework.Data.Framework.Host.Https;

internal sealed class HttpsServerCertificateLoader
{
    public static HttpsServerCertificateLoadResult TryLoad(
        ServerCertificateSettings configuration,
        HostNameSet hostNames,
        ILogger logger,
        ResolvedServerCertificate reusableStoreCertificate = null)
    {
        if (configuration is null)
        {
            return new HttpsServerCertificateLoadResult(false, null, "ConfigurationMissing", []);
        }

        if (configuration.SelectionMode == CertificateSelectionMode.Path
            && (string.IsNullOrWhiteSpace(configuration.Path)
                || string.IsNullOrWhiteSpace(configuration.KeyPath)
                || !File.Exists(configuration.Path)
                || !File.Exists(configuration.KeyPath)))
        {
            return new HttpsServerCertificateLoadResult(false, null, "CertificateNotFound", []);
        }

        if (configuration.SelectionMode == CertificateSelectionMode.Store
            && string.IsNullOrWhiteSpace(configuration.Thumbprint))
        {
            return new HttpsServerCertificateLoadResult(false, null, "CertificateNotFound", []);
        }

        try
        {
            var resolvedCertificate = ServerCertificateProvider.Resolve(
                configuration,
                hostNames,
                logger,
                false,
                reusableStoreCertificate,
                out var warnings);
            return new HttpsServerCertificateLoadResult(true, resolvedCertificate, null, warnings);
        }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith("No server certificate was found", StringComparison.Ordinal))
        {
            return new HttpsServerCertificateLoadResult(false, null, "CertificateNotFound", []);
        }
        catch (Exception ex) when (ex is ArgumentException
                                   or CryptographicException
                                   or IOException
                                   or InvalidOperationException
                                   or NotSupportedException
                                   or PlatformNotSupportedException
                                   or SecurityException
                                   or UnauthorizedAccessException)
        {
            var failingCheck = $"{ex.GetType().Name}: {ex.Message}";
            return new HttpsServerCertificateLoadResult(false, null, failingCheck, []);
        }
    }
}
