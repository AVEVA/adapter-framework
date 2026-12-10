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
using System.Security.Claims;
using System.Threading.Tasks;
using AdapterFramework.Data.Framework.Host.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace AdapterFramework.Data.Framework.Host.Tests.Authentication;

public class AccessAdapterAuthorizationHandler_Identity_Tests
{
    private readonly Mock<ILogger> _loggerMock;

    public AccessAdapterAuthorizationHandler_Identity_Tests()
    {
        _loggerMock = new Mock<ILogger>();
    }

    [Theory]
    [MemberData(nameof(AuthorizationContexts))]
    public async Task HandleAsync_PrincipalIdentityAndMembership_ProducesExpectedAuthorizationResult(
        string caseName,
        ClaimsPrincipal principal,
        bool evaluatorResult,
        bool expectedSuccess)
    {
        var membershipEvaluator = new Mock<IGroupMembershipEvaluator>();
        membershipEvaluator
            .Setup(evaluator => evaluator.IsMember(It.IsAny<ClaimsPrincipal>()))
            .Returns(evaluatorResult);
        var handler = new AccessAdapterAuthorizationHandler(
            new[] { membershipEvaluator.Object }, _loggerMock.Object);
        var requirement = new AccessAdapterRequirement();
        var context = new AuthorizationHandlerContext(
            new[] { requirement },
            principal,
            resource: null);

        await handler.HandleAsync(context);

        Assert.NotEmpty(caseName);
        Assert.Equal(expectedSuccess, context.HasSucceeded);
        if (principal?.Identity?.IsAuthenticated == true)
        {
            membershipEvaluator.Verify(
                evaluator => evaluator.IsMember(principal),
                Times.Once);
        }
        else
        {
            membershipEvaluator.Verify(
                evaluator => evaluator.IsMember(It.IsAny<ClaimsPrincipal>()),
                Times.Never);
        }
    }

    public static IEnumerable<object[]> AuthorizationContexts()
    {
        yield return new object[]
        {
            "Null principal",
            null,
            false,
            false,
        };
        yield return new object[]
        {
            "Missing identity",
            new ClaimsPrincipal(),
            false,
            false,
        };
        yield return new object[]
        {
            "Unauthenticated identity",
            new ClaimsPrincipal(new ClaimsIdentity()),
            false,
            false,
        };
        yield return new object[]
        {
            "Authenticated member",
            CreateAuthenticatedPrincipal("Test"),
            true,
            true,
        };
        yield return new object[]
        {
            "Authenticated non-member",
            CreateAuthenticatedPrincipal("Test"),
            false,
            false,
        };
    }

    private static ClaimsPrincipal CreateAuthenticatedPrincipal(string authenticationType)
    {
        return new ClaimsPrincipal(
            new ClaimsIdentity(
                new[] { new Claim(ClaimTypes.Name, "test-user") },
                authenticationType));
    }
}
