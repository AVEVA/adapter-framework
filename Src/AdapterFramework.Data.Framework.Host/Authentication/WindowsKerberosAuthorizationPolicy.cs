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
using System.Linq;
using System.Threading.Tasks;
using AdapterFramework.Data.Framework.Host.SystemMiddleware;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Logging;

namespace AdapterFramework.Data.Framework.Host.Authentication;


internal sealed class AccessAdapterRequirement
    : IAuthorizationRequirement
{
}

internal sealed class AccessAdapterAuthorizationHandler
    : AuthorizationHandler<AccessAdapterRequirement>
{
    private readonly IEnumerable<IGroupMembershipEvaluator> _groupMembershipEvaluators;
    private readonly ILogger _logger;

    public AccessAdapterAuthorizationHandler(
        IEnumerable<IGroupMembershipEvaluator> groupMembershipEvaluators,
        ILogger logger)
    {
        _groupMembershipEvaluators = groupMembershipEvaluators;
        _logger = logger;
    }

    protected override Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        AccessAdapterRequirement requirement)
    {
        var identity = context.User?.Identity;
        if (identity?.IsAuthenticated != true)
        {
            return Task.CompletedTask;
        }

        if (_groupMembershipEvaluators.Any(
            evaluator => evaluator.IsMember(context.User)))
        {
            context.Succeed(requirement);
        }
        else
        {
            _logger.LogDebug(
                "Access denied: authenticated user {UserName} ({AuthenticationType}) is not a member of the configured adapter authorization group.",
                identity.Name,
                identity.AuthenticationType);
            RecordDenialReason(context.Resource);
        }
        return Task.CompletedTask;
    }

    private void RecordDenialReason(object resource)
    {
        var httpContext = resource switch
        {
            HttpContext context => context,
            AuthorizationFilterContext filterContext => filterContext.HttpContext,
            _ => null,
        };
        var auditFeature = httpContext?.Features.Get<IRequestAuditFeature>();
        if (auditFeature != null)
        {
            var reason = string.Join(
                "; ",
                _groupMembershipEvaluators
                    .Select(evaluator => evaluator.DenialReason)
                    .Where(value => !string.IsNullOrEmpty(value)));

            // Leave the reason unset when no evaluator supplies one, so the audit record uses its default.
            if (reason.Length > 0)
            {
                auditFeature.Reason = reason;
            }
        }
    }
}
