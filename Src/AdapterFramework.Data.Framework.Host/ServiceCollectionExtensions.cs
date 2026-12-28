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
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using AdapterFramework.Data.Framework.Host.Configuration;

namespace AdapterFramework.Data.Framework.Host;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Configures the HSTS options from <paramref name="hstsSettings"/>. The default excluded hosts
    /// (localhost, 127.0.0.1 and [::1]) are kept, so loopback responses never carry the header.
    /// </summary>
    public static IServiceCollection AddHstsFromSettings(this IServiceCollection services, HstsSettings hstsSettings)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(hstsSettings);

        return services.AddHsts(options =>
        {
            options.MaxAge = TimeSpan.FromDays(hstsSettings.MaxAgeDays);
            options.IncludeSubDomains = hstsSettings.IncludeSubDomains;
            options.Preload = hstsSettings.Preload;
        });
    }
}
