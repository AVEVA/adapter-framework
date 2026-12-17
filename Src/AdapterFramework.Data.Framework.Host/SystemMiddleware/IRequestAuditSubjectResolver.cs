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
using System.Security.Claims;

namespace AdapterFramework.Data.Framework.Host.SystemMiddleware;

/// <summary>
/// Resolves the audited caller identity for an authenticated principal produced by one authentication mode.
/// </summary>
/// <remarks>
/// Each authentication mode (for example Kerberos or OpenID Connect Bearer) registers its own resolver in
/// dependency injection. <see cref="RequestAuditMiddleware"/> uses the first resolver that recognizes the
/// principal. Unauthenticated callers are recorded as anonymous without consulting any resolver.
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
}

/// <summary>
/// Describes the caller written to a request audit record.
/// </summary>
/// <param name="Name">The caller name, such as a Windows account name or the configured Bearer caller-claim value.</param>
/// <param name="Sid">The caller security identifier, or <see langword="null" /> if the mechanism has none.</param>
/// <param name="Mechanism">The authentication mechanism, such as <c>Kerberos</c>, <c>NTLM</c> or <c>Bearer</c>.</param>
internal readonly record struct RequestAuditSubject(string Name, string Sid, string Mechanism);
