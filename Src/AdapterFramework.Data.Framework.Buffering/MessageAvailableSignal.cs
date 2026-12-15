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
using System.Threading;
using System.Threading.Tasks;

namespace AdapterFramework.Data.Framework.Buffering;

/// <summary>
/// Wakes a queue consumer as soon as a message is queued, so it does not have to poll an empty queue.
/// </summary>
/// <remarks>
/// Signals are coalesced: any number of <see cref="Set"/> calls before the consumer waits end only its next wait.
/// The consumer must check its queue after every wait, because a wait can also end on its timeout.
/// </remarks>
public sealed class MessageAvailableSignal : IDisposable
{
    private readonly SemaphoreSlim _signal = new(0, 1);

    /// <summary>
    /// Wakes the consumer, or ends its next wait immediately if it is not waiting. Does nothing after disposal.
    /// </summary>
    public void Set()
    {
        if (_signal.CurrentCount > 0)
        {
            return;
        }

        try
        {
            _signal.Release();
        }
        catch (SemaphoreFullException)
        {
            // Another producer set it first.
        }
        catch (ObjectDisposedException)
        {
            // The consumer has stopped.
        }
    }

    /// <summary>
    /// Waits until a message may have been queued, or until <paramref name="timeout"/> elapses.
    /// </summary>
    /// <param name="timeout">The longest time to wait.</param>
    /// <param name="cancellationToken">Stops the wait.</param>
    /// <returns>A task that completes when the wait ends.</returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    public Task WaitAsync(TimeSpan timeout, CancellationToken cancellationToken) => _signal.WaitAsync(timeout, cancellationToken);

    /// <inheritdoc/>
    public void Dispose() => _signal.Dispose();
}
