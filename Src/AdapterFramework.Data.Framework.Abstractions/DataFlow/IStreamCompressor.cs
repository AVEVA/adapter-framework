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
using System.IO;

namespace AdapterFramework.Data.Framework.Abstractions.DataFlow;

/// <summary>
/// An <see cref="ICompressor"/> that can also compress data as it is written to a stream, so a large payload can be
/// compressed while it is serialized instead of being held in memory uncompressed.
/// </summary>
public interface IStreamCompressor : ICompressor
{
    /// <summary>
    /// Creates a stream that compresses data into <paramref name="destination"/> using the compressor's format.
    /// The output must decompress to the original data; its bytes and length may differ from
    /// <see cref="ICompressor.Compress(byte[])"/> for the same input.
    /// </summary>
    /// <param name="destination">The stream that receives the compressed data. It is left open.</param>
    /// <returns>The compressing stream. Disposing it writes the remaining compressed data.</returns>
    Stream CreateCompressionStream(Stream destination);
}
