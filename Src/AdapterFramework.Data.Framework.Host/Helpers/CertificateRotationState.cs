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
using System.Security.Cryptography.X509Certificates;
using AdapterFramework.Data.Framework.Host.Configuration;
using Microsoft.Extensions.Logging;

namespace AdapterFramework.Data.Framework.Host.Helpers;

// ToDo: Implement the certificate rotation. 
internal sealed class CertificateRotationState
{
    private X509Certificate2 _currentCertificate;

    public static CertificateRotationState Initialize(ServerCertificateSettings serverCertificateSettings, HostNameSet hostNames, ILogger logger)
    {   
        if (serverCertificateSettings == null)
        {
            throw new InvalidOperationException("ApplicationSettings:Https:ServerCertificate is null.");
        }

        var state = new CertificateRotationState
        {
            _currentCertificate = ServerCertificateProvider.Resolve(serverCertificateSettings, hostNames, logger)
        };

        logger.LogInformation("Server certificate loaded successfully. Subject: {Subject}, Thumbprint: {Thumbprint}, NotBefore: {NotBefore}, NotAfter: {NotAfter}",
            state._currentCertificate.Subject,
            state._currentCertificate.Thumbprint,
            state._currentCertificate.NotBefore,
            state._currentCertificate.NotAfter);        

        return state;
    }

    public X509Certificate2 GetCurrentServerCertificate()
    {
        return _currentCertificate;
    }
}
