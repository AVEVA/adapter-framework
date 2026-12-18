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
using System.Collections.Generic;
using AdapterFramework.Data.Framework.Host.Configuration;
using AdapterFramework.Data.Framework.Host.Helpers;

namespace AdapterFramework.Data.Framework.Host.Https;

internal sealed class HttpsServerCertificateValidator
{
    public static HttpsServerCertificateLoadResult Validate(
        ServerCertificateSettings configuration,
        ResolvedServerCertificate resolvedCertificate,
        HostNameSet hostNames)
    {
        if (resolvedCertificate?.Leaf is null)
        {
            return new HttpsServerCertificateLoadResult(false, null, "CertificateNotFound", []);
        }

        var isValid = ServerCertificatePolicyValidator.ValidateRuntime(
            resolvedCertificate.Leaf,
            hostNames,
            configuration.ValidationMode,
            out List<string> errors,
            out List<string> warnings,
            allowUntrustedRoot: true,
            resolvedCertificate.Intermediates);

        var failureCheck = isValid ? null : string.Join("; ", errors);
        return new HttpsServerCertificateLoadResult(isValid, isValid ? resolvedCertificate : null, failureCheck, warnings);
    }
}
