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
using Microsoft.Extensions.Logging;

namespace AdapterFramework.Data.Framework.Logger;

/// <summary>
/// Writes structured request audit events to the System log.
/// </summary>
public interface IRequestAuditLogger : ILogger
{
    /// <summary>
    /// Writes a request audit event at the specified log level.
    /// </summary>
    /// <param name="logLevel">The severity level for the audit event.</param>
    /// <param name="auditEvent">The request audit event to write.</param>
    void LogRequestAudit(LogLevel logLevel, RequestAuditEvent auditEvent);
}
