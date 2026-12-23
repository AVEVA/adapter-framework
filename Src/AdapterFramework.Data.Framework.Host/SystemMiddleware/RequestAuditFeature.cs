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

namespace AdapterFramework.Data.Framework.Host.SystemMiddleware;

/// <summary>
/// Carries authentication and authorization decisions for the request audit record.
/// </summary>
/// <remarks>
/// <see cref="RequestAuditMiddleware"/> sets this feature on <c>HttpContext.Features</c> for audited
/// (POST, PUT, PATCH and DELETE) requests only, so callers must handle a <see langword="null" /> feature.
/// Authentication handlers and authorization handlers record their decision here so the audit does not
/// re-evaluate authentication or policy.
/// </remarks>
internal interface IRequestAuditFeature
{
    /// <summary>
    /// Gets or sets the safe, human-readable reason for a denied or unauthenticated request.
    /// </summary>
    /// <value>A reason such as <c>not a member of local group '&lt;name&gt;' (&lt;SID&gt;)</c>, or <see langword="null" /> to use the default reason.</value>
    string? Reason { get; set; }

    /// <summary>
    /// Gets or sets a value that indicates whether a 401 response is an intermediate authentication challenge.
    /// </summary>
    /// <value><see langword="true" /> if the 401 response is part of a normal authentication handshake and must not be audited; otherwise, <see langword="false" />. The default is <see langword="false" />.</value>
    bool IsIntermediateChallenge { get; set; }
}

internal sealed class RequestAuditFeature : IRequestAuditFeature
{
    /// <inheritdoc />
    public string? Reason { get; set; }

    /// <inheritdoc />
    public bool IsIntermediateChallenge { get; set; }
}
