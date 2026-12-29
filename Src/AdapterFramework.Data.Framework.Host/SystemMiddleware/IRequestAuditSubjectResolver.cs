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

using System.Security.Claims;
using Microsoft.AspNetCore.Http;

namespace AdapterFramework.Data.Framework.Host.SystemMiddleware;

/// <summary>
/// Resolves the audited caller identity, and classifies handshake challenges, for one authentication mode.
/// </summary>
/// <remarks>
/// The active authentication mode (for example Kerberos or OpenID Connect Bearer) registers its resolver in
/// dependency injection. None mode does not require a resolver. Unauthenticated callers are recorded as
/// anonymous without consulting the resolver; authenticated callers that cannot be resolved are recorded as unknown.
/// Resolvers must return only identity values that are safe to log, never tokens, tickets or claim sets.
/// </remarks>
internal interface IRequestAuditSubjectResolver
{
    /// <summary>
    /// Attempts to resolve the audited subject for an authenticated principal.
    /// </summary>
    /// <param name="principal">The authenticated principal for the request.</param>
    /// <param name="subject">When this method returns, contains the resolved subject if the principal was recognized. This parameter is treated as uninitialized.</param>
    /// <returns><see langword="true" /> if this resolver recognized the principal; otherwise, <see langword="false" />.</returns>
    bool TryResolve(ClaimsPrincipal principal, out RequestAuditSubject subject);

    /// <summary>
    /// Determines whether a 401 response is an intermediate step of the mode's authentication handshake.
    /// </summary>
    /// <param name="context">The HTTP request context after the response status and headers are set.</param>
    /// <returns><see langword="true" /> if the 401 continues the handshake and must not be audited; otherwise, <see langword="false" />.</returns>
    /// <remarks>The default treats every 401 as final, which suits single-round-trip schemes such as Bearer.</remarks>
    bool IsIntermediateChallenge(HttpContext context) => false;
}

/// <summary>
/// Describes the caller written to a request audit record.
/// </summary>
/// <param name="Name">The caller name, such as a Windows account name or the configured Bearer caller-claim value.</param>
/// <param name="Sid">The caller security identifier, or <see langword="null" /> if the mechanism has none.</param>
/// <param name="Mechanism">The authentication mechanism, such as <c>Kerberos</c>, <c>NTLM</c> or <c>Bearer</c>, or <see langword="null" /> when unavailable.</param>
internal readonly record struct RequestAuditSubject(string Name, string? Sid, string? Mechanism);
