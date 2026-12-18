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
using System.Security.Cryptography.X509Certificates;

namespace AdapterFramework.Data.Framework.Host.Tests.Helpers;

internal sealed class CaChain : IDisposable
{
    public X509Certificate2 Root { get; }
    public X509Certificate2 Intermediate { get; }
    public X509Certificate2 Leaf { get; }
    public string LeafKeyPem { get; }
    public string LeafCertPem { get; }
    public string IntermediateCertPem { get; }
    public string RootCertPem { get; }

    public CaChain(
        X509Certificate2 root,
        X509Certificate2 intermediate,
        X509Certificate2 leaf,
        string leafKeyPem,
        string leafCertPem,
        string intermediateCertPem,
        string rootCertPem)
    {
        Root = root;
        Intermediate = intermediate;
        Leaf = leaf;
        LeafKeyPem = leafKeyPem;
        LeafCertPem = leafCertPem;
        IntermediateCertPem = intermediateCertPem;
        RootCertPem = rootCertPem;
    }

    public void Dispose()
    {
        Leaf?.Dispose();
        Intermediate?.Dispose();
        Root?.Dispose();
    }
}
