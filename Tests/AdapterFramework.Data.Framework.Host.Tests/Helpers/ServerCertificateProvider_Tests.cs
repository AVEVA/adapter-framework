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
using System.IO;
using System.Linq;
using System.Security.Cryptography.X509Certificates;
using AdapterFramework.Data.Framework.Host.Configuration;
using AdapterFramework.Data.Framework.Host.Helpers;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AdapterFramework.Data.Framework.Host.Tests.Helpers;

public sealed class ServerCertificateProvider_Tests : IDisposable
{
    private static readonly HostNameSet _hostNames = CertificateFactory.HostNames("h", "h.example.com");
    private readonly string _tempDir;

    public ServerCertificateProvider_Tests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "fullchain-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void Resolve_FullChainPem_LoadsIntermediatesAndSucceeds()
    {
        using var chain = CertificateFactory.CreateCaChain(leafDnsNames: ["h.example.com"]);
        var certPemPath = Path.Combine(_tempDir, "fullchain.pem");
        var keyPemPath = Path.Combine(_tempDir, "leaf.key");

        File.WriteAllText(
            certPemPath,
            chain.LeafCertPem + Environment.NewLine +
            chain.IntermediateCertPem + Environment.NewLine +
            chain.RootCertPem + Environment.NewLine);

        File.WriteAllText(keyPemPath, chain.LeafKeyPem);

        var settings = new ServerCertificateSettings
        {
            SelectionMode = CertificateSelectionMode.Path,
            Path = certPemPath,
            KeyPath = keyPemPath
        };

        using var resolved = ServerCertificateProvider.Resolve(
            settings,
            CertificateFactory.HostNames("h", "h.example.com"),
            NullLogger.Instance);

        Assert.Equal(chain.Leaf.Thumbprint, resolved.Leaf.Thumbprint);

        var intermediates = resolved.Intermediates.Cast<X509Certificate2>().ToList();
        Assert.Contains(intermediates, c => c.Thumbprint == chain.Intermediate.Thumbprint);        
    }

    [Fact]
    public void Resolve_PathModeMissingFile_Throws()
    {
        var missing = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var settings = new ServerCertificateSettings { SelectionMode = CertificateSelectionMode.Path, Path = missing + ".pem", KeyPath = missing + ".key" };

        Assert.ThrowsAny<IOException>(() => ServerCertificateProvider.Resolve(settings, _hostNames, NullLogger.Instance));
    }

    [Fact]
    public void Resolve_StoreModeThumbprintNotFound_ThrowsNotFound()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var settings = new ServerCertificateSettings
        {
            SelectionMode = CertificateSelectionMode.Store,
            StoreLocation = StoreLocation.CurrentUser,
            Thumbprint = new string('0', 40),
        };

        var ex = Assert.Throws<InvalidOperationException>(() => ServerCertificateProvider.Resolve(settings, _hostNames, NullLogger.Instance));
        Assert.Contains("No server certificate was found", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("81a8910388c258b611faf5602bd67f8460d6d1c7G", false)]                   // invalid character G at end
    [InlineData("81a8910388c258b611faf5602bGd67f8460d6d1c7", false)]                   // invalid character G in between
    [InlineData("81a8910388c258b611faf5602bd67f8460d6d1c7", true)]                     // lower case
    [InlineData("81 A8 91 03 88 C2 58 B6 11 FA F5 60 2B D6 7F 84 60 D6 D1 C7", true)]  // spaces from MMC
    [InlineData("\u200E81A8910388C258B611FAF5602BD67F8460D6D1C7", true)]               // hidden mark from MMC
    [InlineData(" 81A8910388C258B611FAF5602BD67F8460D6D1C7\t", true)]
    public void NormalizeThumbprint_RemovesWhitespaceAndUpperCases(string input, bool isValid)
    {
        var result = ServerCertificateProvider.NormalizeThumbprint(input, out var normalizedThumbprint, out var errorMessage);

        if (isValid)
        {
            Assert.True(result);
            Assert.Null(errorMessage);
            Assert.Equal("81A8910388C258B611FAF5602BD67F8460D6D1C7", normalizedThumbprint);
        }
        else
        {
            Assert.False(result);
            Assert.NotNull(errorMessage);
            Assert.Null(normalizedThumbprint);
        }
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            /* best-effort temp dir cleanup */
        }
    }
}
