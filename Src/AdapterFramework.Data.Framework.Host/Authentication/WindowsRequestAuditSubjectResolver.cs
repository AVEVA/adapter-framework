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
#nullable enable

using System;
using System.Security.Claims;
using System.Security.Principal;
using System.Threading.Tasks;
using AdapterFramework.Data.Framework.Host.SystemMiddleware;
using Microsoft.AspNetCore.Authentication.Negotiate;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

namespace AdapterFramework.Data.Framework.Host.Authentication;

/// <summary>
/// Resolves the audited caller, and classifies handshake challenges, for the Negotiate (Kerberos or NTLM) handler.
/// </summary>
/// <remarks>
/// Records only the Windows account name, the account SID and the negotiated security package.
/// Group claims, tickets and tokens are never read.
/// </remarks>
internal sealed class WindowsRequestAuditSubjectResolver : IRequestAuditSubjectResolver
{
    internal const string KerberosMechanism = "Kerberos";
    internal const string NtlmMechanism = "NTLM";
    internal const string NegotiateMechanism = "Negotiate";
    internal const string AuthenticationFailedReason = "Negotiate credential validation failed";
    private static readonly string[] ChallengeSchemes = [NegotiateDefaults.AuthenticationScheme, NtlmMechanism];

    /// <inheritdoc />
    public bool TryResolve(ClaimsPrincipal principal, out RequestAuditSubject subject)
    {
        if (!OperatingSystem.IsWindows() ||
            principal.Identity is not WindowsIdentity windowsIdentity ||
            string.IsNullOrEmpty(windowsIdentity.Name))
        {
            subject = default;
            return false;
        }

        subject = new RequestAuditSubject(
            windowsIdentity.Name,
            windowsIdentity.User?.Value,
            GetMechanism(windowsIdentity.AuthenticationType));
        return true;
    }

    /// <inheritdoc />
    /// <remarks>
    /// A 401 is intermediate when the request carried no <c>Authorization</c> header (the first leg of every
    /// Negotiate exchange) or when the response carries a continuation token for another round trip (multi-leg NTLM).
    /// Any other 401 is a final authentication failure.
    /// </remarks>
    public bool IsIntermediateChallenge(HttpContext context)
    {
        if (context.Response.StatusCode != StatusCodes.Status401Unauthorized)
        {
            return false;
        }

        if (StringValues.IsNullOrEmpty(context.Request.Headers.Authorization))
        {
            return true;
        }

        foreach (var challenge in context.Response.Headers.WWWAuthenticate)
        {
            if (HasContinuationToken(challenge))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Records a safe reason when the Negotiate handler rejects the caller's credentials.
    /// </summary>
    /// <param name="context">The HTTP request context.</param>
    /// <returns>A completed task.</returns>
    /// <remarks>The exception is intentionally not recorded because its message can contain caller-supplied data.</remarks>
    internal static Task RecordAuthenticationFailure(HttpContext context)
    {
        var auditFeature = context.Features.Get<IRequestAuditFeature>();
        if (auditFeature != null)
        {
            auditFeature.Reason = AuthenticationFailedReason;
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Maps a Windows security package name to the audited mechanism.
    /// </summary>
    /// <param name="authenticationType">The authentication type reported by the Windows identity.</param>
    /// <returns><c>Kerberos</c>, <c>NTLM</c>, or <c>Negotiate</c> when the package is not reported.</returns>
    internal static string GetMechanism(string? authenticationType)
    {
        if (string.Equals(authenticationType, KerberosMechanism, StringComparison.OrdinalIgnoreCase))
        {
            return KerberosMechanism;
        }

        if (string.Equals(authenticationType, NtlmMechanism, StringComparison.OrdinalIgnoreCase))
        {
            return NtlmMechanism;
        }

        // Never echo an unexpected package value; it is not part of the audit vocabulary.
        return NegotiateMechanism;
    }

    private static bool HasContinuationToken(string? challenge)
    {
        if (string.IsNullOrWhiteSpace(challenge))
        {
            return false;
        }

        foreach (var scheme in ChallengeSchemes)
        {
            if (challenge.Length > scheme.Length &&
                challenge.StartsWith(scheme, StringComparison.OrdinalIgnoreCase) &&
                challenge[scheme.Length] == ' ' &&
                !string.IsNullOrWhiteSpace(challenge[(scheme.Length + 1)..]))
            {
                return true;
            }
        }

        return false;
    }
}
