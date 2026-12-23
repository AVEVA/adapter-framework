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

namespace AdapterFramework.Data.Framework.Logger;

/// <summary>
/// Contains the structured fields for a configuration request audit record.
/// </summary>
public sealed record RequestAuditEvent
{
    /// <summary>
    /// Gets or initializes the authenticated subject or anonymous marker.
    /// </summary>
    public required string Subject { get; init; }

    /// <summary>
    /// Gets or initializes the subject security identifier, when available.
    /// </summary>
    public string? SubjectSid { get; init; }

    /// <summary>
    /// Gets or initializes the authentication mechanism, when available.
    /// </summary>
    public string? Mechanism { get; init; }

    /// <summary>
    /// Gets or initializes the remote IP address, when available.
    /// </summary>
    public string? RemoteIp { get; init; }

    /// <summary>
    /// Gets or initializes the HTTP method.
    /// </summary>
    public required string Method { get; init; }

    /// <summary>
    /// Gets or initializes the matched route template, when available.
    /// </summary>
    public string? RouteTemplate { get; init; }

    /// <summary>
    /// Gets or initializes the component identifier, when present.
    /// </summary>
    public string? ComponentId { get; init; }

    /// <summary>
    /// Gets or initializes the HTTP response status code.
    /// </summary>
    public int StatusCode { get; init; }

    /// <summary>
    /// Gets or initializes the outcome of the request.
    /// </summary>
    public required string Outcome { get; init; }

    /// <summary>
    /// Gets or initializes the request duration in milliseconds.
    /// </summary>
    public double DurationMs { get; init; }

    /// <summary>
    /// Gets or initializes the request trace identifier.
    /// </summary>
    public required string TraceId { get; init; }

    /// <summary>
    /// Gets or initializes the decision reason, when available.
    /// </summary>
    public string? Reason { get; init; }

    /// <summary>
    /// Gets or initializes the facet route value, when present.
    /// </summary>
    public string? Facet { get; init; }

    /// <summary>
    /// Gets or initializes the function route value, when present.
    /// </summary>
    public string? Function { get; init; }

    /// <summary>
    /// Gets or initializes the operation route value, when present.
    /// </summary>
    public string? Operation { get; init; }
}
