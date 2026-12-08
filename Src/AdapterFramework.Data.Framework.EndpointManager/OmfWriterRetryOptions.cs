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

namespace AdapterFramework.Data.Framework.EndpointManager;

/// <summary>
/// Controls when an <see cref="OmfWriter"/> gives up on a body that keeps getting an answer that may be caused by the
/// body's content, such as 500 Internal Server Error on data.
/// </summary>
/// <remarks>
/// The writer gives up only when both limits are reached: at least <see cref="GiveUpAttempts"/> such answers, and at
/// least <see cref="GiveUpDuration"/> since the first one. Answers that mean the endpoint is down or busy, such as
/// transport errors, timeouts, 401, 429, 502, 503, and 504, never count, so those bodies are retried until they're
/// delivered. After giving up on a body, the writer doesn't give up on another one until the endpoint returns a 2xx for
/// any body, so an endpoint that answers 500 to everything costs at most one body.
/// </remarks>
public sealed class OmfWriterRetryOptions
{
    /// <summary>
    /// The default for <see cref="GiveUpAttempts"/>.
    /// </summary>
    public const int DefaultGiveUpAttempts = 20;

    /// <summary>
    /// The default for <see cref="GiveUpDuration"/>.
    /// </summary>
    public static readonly TimeSpan DefaultGiveUpDuration = TimeSpan.FromHours(1);

    private readonly int _giveUpAttempts = DefaultGiveUpAttempts;
    private readonly TimeSpan _giveUpDuration = DefaultGiveUpDuration;
    private readonly TimeProvider _timeProvider = TimeProvider.System;

    /// <summary>
    /// Gets the options the writer uses when none are given.
    /// </summary>
    public static OmfWriterRetryOptions Default { get; } = new();

    /// <summary>
    /// Gets the number of answers that may be caused by the body's content that a body must get before the writer gives
    /// up on it. Zero turns giving up off, so the writer retries every body until it's delivered.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public int GiveUpAttempts
    {
        get => _giveUpAttempts;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _giveUpAttempts = value;
        }
    }

    /// <summary>
    /// Gets the minimum time from a body's first answer that may be caused by its content until the writer may give up
    /// on it.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public TimeSpan GiveUpDuration
    {
        get => _giveUpDuration;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, TimeSpan.Zero);
            _giveUpDuration = value;
        }
    }

    /// <summary>
    /// Gets the clock the writer uses to measure <see cref="GiveUpDuration"/>. Defaults to <see cref="TimeProvider.System"/>.
    /// </summary>
    /// <exception cref="ArgumentNullException">The value is null.</exception>
    public TimeProvider TimeProvider
    {
        get => _timeProvider;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            _timeProvider = value;
        }
    }

    /// <summary>
    /// Gets whether the writer may give up on a body.
    /// </summary>
    public bool GiveUpEnabled => GiveUpAttempts > 0;
}
