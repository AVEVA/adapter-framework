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
/// An <see cref="ISerializer"/> that can also write directly to a stream, so a large payload can be compressed while
/// it is serialized instead of being held in memory uncompressed.
/// </summary>
public interface IStreamSerializer : ISerializer
{
    /// <summary>
    /// Serializes <paramref name="objectToBeSerialized"/> to <paramref name="destination"/>. The output must equal
    /// the bytes returned by <see cref="ISerializer.Serialize{T}(T)"/>.
    /// </summary>
    /// <typeparam name="T">The type to serialize as.</typeparam>
    /// <param name="destination">The stream to write to. It is left open.</param>
    /// <param name="objectToBeSerialized">The object to serialize.</param>
    void Serialize<T>(Stream destination, T objectToBeSerialized);
}
