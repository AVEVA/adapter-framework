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
using System.Runtime.Versioning;
using System.Security.Claims;
using System.Security.Principal;
using System.Threading.Tasks;
using AdapterFramework.Data.Framework.Host.Authentication;
using AdapterFramework.Data.Framework.Host.SystemMiddleware;
using AdapterFramework.Data.Framework.Host.Tests.Helpers;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace AdapterFramework.Data.Framework.Host.Tests.Authentication;

public class WindowsRequestAuditSubjectResolver_Tests
{
    [Theory]
    [InlineData(401, null, "Negotiate", true)]
    [InlineData(401, "Negotiate type1-token", "Negotiate type2-token", true)]
    [InlineData(401, "NTLM type1-token", "NTLM type2-token", true)]
    [InlineData(401, "Negotiate bad-token", "Negotiate", false)]
    [InlineData(401, "Basic credentials", "Negotiate", false)]
    [InlineData(401, "Negotiate token", null, false)]
    [InlineData(403, null, null, false)]
    [InlineData(204, "Negotiate token", "Negotiate mutual-token", false)]
    public void IsIntermediateChallenge_RequestAndResponse_ClassifiesHandshake(
        int statusCode,
        string authorization,
        string challenge,
        bool expected)
    {
        var context = new DefaultHttpContext();
        context.Response.StatusCode = statusCode;
        if (authorization != null)
        {
            context.Request.Headers.Authorization = authorization;
        }

        if (challenge != null)
        {
            context.Response.Headers.WWWAuthenticate = challenge;
        }

        IRequestAuditSubjectResolver resolver = new WindowsRequestAuditSubjectResolver();
        Assert.Equal(expected, resolver.IsIntermediateChallenge(context));
    }

    [Fact]
    public async Task RecordAuthenticationFailure_AuditFeaturePresent_RecordsSafeReason()
    {
        var context = new DefaultHttpContext();
        var auditFeature = new RequestAuditFeature();
        context.Features.Set<IRequestAuditFeature>(auditFeature);

        await WindowsRequestAuditSubjectResolver.RecordAuthenticationFailure(context);

        Assert.Equal(WindowsRequestAuditSubjectResolver.AuthenticationFailedReason, auditFeature.Reason);
    }

    [Theory]
    [InlineData("Kerberos", "Kerberos")]
    [InlineData("ntlm", "NTLM")]
    [InlineData("Negotiate", "Negotiate")]
    [InlineData("Unexpected\r\nValue", "Negotiate")]
    [InlineData(null, "Negotiate")]
    public void GetMechanism_AuthenticationType_ReturnsAuditMechanism(string authenticationType, string expected)
    {
        Assert.Equal(expected, WindowsRequestAuditSubjectResolver.GetMechanism(authenticationType));
    }

    [WindowsFact]
    [SupportedOSPlatform("windows")]
    public void TryResolve_WindowsIdentity_ReturnsAccountNameAndSid()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var resolver = new WindowsRequestAuditSubjectResolver();

        Assert.True(resolver.TryResolve(new ClaimsPrincipal(identity), out var subject));
        Assert.Equal(identity.Name, subject.Name);
        Assert.Equal(identity.User?.Value, subject.Sid);
        Assert.NotNull(subject.Mechanism);
    }

    [Fact]
    public void TryResolve_NonWindowsIdentity_ReturnsFalse()
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.Name, "claim-canary")],
            "Kerberos"));
        var resolver = new WindowsRequestAuditSubjectResolver();

        Assert.False(resolver.TryResolve(principal, out _));
    }
}
